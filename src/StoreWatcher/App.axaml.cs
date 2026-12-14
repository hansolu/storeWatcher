using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using StoreWatcher.Services;
using StoreWatcher.Views;

namespace StoreWatcher;

public partial class App : Application
{
    public AppConfig Config { get; private set; } = new();
    public AppState State { get; private set; } = new();
    public CheckReport? LastReport { get; private set; }
    /// <summary>창에서 아직 확인하지 않은 변경 (NEW 배지)</summary>
    public HashSet<string> Unseen { get; } = new();
    /// <summary>고양이가 아직 말해주지 않은 변경 (머리 위 ! 표시)</summary>
    public List<StoreEvent> CatNews { get; } = new();
    public bool IsChecking { get; private set; }
    public string? LastError { get; private set; }
    /// <summary>팀 설정을 막 가져왔을 때 창 위에 한 번 보여줄 안내</summary>
    public string? TeamImportMessage { get; set; }
    public bool TeamImportFailed { get; private set; }

    /// <summary>상태가 바뀌면 창 갱신</summary>
    public event Action? Changed;

    private MainWindow? _window;
    private CatWindow? _cat;
    private NativeMenuItem? _statusItem;
    private DispatcherTimer? _timer;
    private DateTime _lastIntervalCheck = DateTime.Now;
    private IDisposable? _showRequests;

    public static App Instance => (App)Current!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();

        // 다른 StoreWatcher가 응답 없이 잠금을 잡고 있음 → 끄고 새로 실행할지 물어봄
        if (Program.InstanceLock == null)
        {
            new AlreadyRunningWindow().Show();
            return;
        }
        Start();
    }

    /// <summary>잠금을 잡은 뒤의 실제 시작</summary>
    public void Start()
    {
        _showRequests = SingleInstance.WatchShowRequests(() => Dispatcher.UIThread.Post(() =>
        {
            ShowCat();
            ShowWindow();
        }));

        Config = Storage.LoadConfig();
        State = Storage.LoadState();
        var firstRun = !File.Exists(Storage.ConfigPath);
        if (firstRun) Storage.Save(Config);

        // 팀용 zip 으로 받았으면 같이 들어 있는 팀 설정(계정·앱)을 처음 한 번 가져옴
        TeamConfig.MergeResult? teamImport = null;
        try
        {
            teamImport = TeamConfig.ImportBundledOnce(Config, SecretStore.Set);
            if (teamImport != null) Storage.Save(Config);
        }
        catch (Exception e)
        {
            TeamImportFailed = true;
            TeamImportMessage = $"팀 설정을 가져오지 못했어요: {e.Message}";
        }

        SetupTray();
        OsIntegration.RepairLaunchAtLogin();

        // 켜둔 채 날짜가 바뀌거나(잠자기 후 등) 주기가 되면 자동 확인
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _timer.Tick += async (_, _) =>
        {
            var newDay = Config.DailyCheck && (State.LastCheckedLocal?.Date ?? DateTime.MinValue) < DateTime.Today;
            var interval = Config.IntervalHours > 0 && DateTime.Now - _lastIntervalCheck >= TimeSpan.FromHours(Config.IntervalHours);
            if (newDay || interval) await CheckNowAsync();
        };
        _timer.Start();

        // 평소엔 화면에 고양이만. 처음 실행이면 계정 연결을 위해 설정 창도 연다.
        ShowCat();
        if (teamImport != null)
            TeamImportMessage = $"팀 설정을 가져왔어요 · 계정 {teamImport.AccountsAdded + teamImport.AccountsUpdated}개, 앱 {teamImport.TargetsAdded}개(처음엔 모두 꺼짐). 맡은 앱은 계정·앱 탭의 '감시할 앱 고르기'에서 켜세요.";
        if (firstRun || TeamImportMessage != null) ShowWindow();
        if (teamImport is { TargetsAdded: > 0 })
            ShowAppPicker(null, _window,
                $"팀 설정으로 앱 {teamImport.TargetsAdded}개를 받았어요. 처음엔 모두 꺼져 있어요. 본인이 맡은 앱을 검색해서 체크하고 저장하세요.");
        if (Program.CatDemo)
        {
            CatNews.Add(new StoreEvent { Kind = EventKind.Updated, Platform = Platform.GooglePlay, AppName = "내 게임", Version = "1.2.3", PreviousVersion = "1.2.2", Memo = "신규 스테이지 추가" });
            CatNews.Add(new StoreEvent { Kind = EventKind.Approved, Platform = Platform.AppStore, AppName = "내 게임", Version = "1.2.3" });
            return;
        }
        // 실행(= 로그인) 시 바로 확인. 방금 확인했으면 건너뜀 (다시 켤 때마다 조회 한도를 쓰지 않게)
        if (Watcher.ShouldCheckOnLaunch(State.LastCheckedLocal, DateTime.Now))
            Dispatcher.UIThread.Post(async () => await CheckNowAsync(), DispatcherPriority.Background);
    }

    private void SetupTray()
    {
        _statusItem = new NativeMenuItem("아직 확인 전") { IsEnabled = false };

        var open = new NativeMenuItem("설정 열기");
        open.Click += (_, _) => ShowWindow();
        var callCat = new NativeMenuItem("고양이 불러오기");
        callCat.Click += (_, _) => { ShowCat(); _cat?.ResetPosition(); };
        var check = new NativeMenuItem("지금 확인");
        check.Click += async (_, _) => await CheckNowAsync();
        var quit = new NativeMenuItem("종료");
        quit.Click += (_, _) => Quit();

        var menu = new NativeMenu();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(open);
        menu.Items.Add(check);
        menu.Items.Add(callCat);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(quit);

        // macOS: 메뉴바용 흑백 템플릿 아이콘 / Windows: 컬러 아이콘
        var iconFile = OperatingSystem.IsMacOS() ? "tray.png" : "tray-color.png";
        var tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri($"avares://StoreWatcher/Assets/{iconFile}"))),
            ToolTipText = "StoreWatcher",
            Menu = menu,
            IsVisible = true,
        };
        if (OperatingSystem.IsMacOS()) MacOSProperties.SetIsTemplateIcon(tray, true);
        tray.Clicked += (_, _) => ShowWindow(); // Windows: 트레이 아이콘 클릭 시 창 열기

        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    /// <summary>
    /// 종료. 정상 종료를 시도하고, 2초 안에 끝나지 않으면 강제로 끝냄
    /// (메뉴 클릭이 종료 요청을 놓치거나 창 정리가 멈춰도 프로세스가 남지 않게)
    /// </summary>
    public void Quit()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            Environment.Exit(0);
        });
        _showRequests?.Dispose();
        _timer?.Stop();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
        else Environment.Exit(0);
    }

    public void ShowWindow()
    {
        if (_window == null)
        {
            _window = new MainWindow();
            _window.Closed += (_, _) => _window = null;
        }
        _window.Topmost = Config.AlwaysOnTop;
        _window.Show();
        _window.Activate();
    }

    public void ShowCat()
    {
        if (_cat == null)
        {
            _cat = new CatWindow();
            _cat.Closed += (_, _) => _cat = null;
        }
        _cat.Show();
    }

    public void SaveConfig()
    {
        Storage.Save(Config);
        Changed?.Invoke();
    }

    /// <summary>키 저장 → 앱 목록 조회로 연결 확인 → 실패하면 되돌림. 새로 추가된 앱 수를 돌려줌</summary>
    public async Task<int> AddAccountAsync(Account account, string secret)
    {
        SecretStore.Set(account.Id, secret);
        Config.Accounts.Add(account);
        try
        {
            var added = await Task.Run(() => Watcher.SyncAccountAsync(Config, account));
            SaveConfig();
            _ = CheckNowAsync(); // 기준값 저장
            return added;
        }
        catch
        {
            Config.Accounts.Remove(account);
            SecretStore.Delete(account.Id);
            throw;
        }
    }

    /// <summary>고양이 스킨 바꾸기 (CatSkins.BuiltIn id 또는 "custom")</summary>
    public void SetCatSkin(string id)
    {
        Config.CatSkin = id;
        SaveConfig();
        _cat?.ReloadSkin();
    }

    /// <summary>설정 창을 '설정' 탭으로 열기</summary>
    public void ShowSettings()
    {
        ShowWindow();
        _window?.ShowSettingsTab();
    }

    /// <summary>감시할 앱 고르기 창 (accountId 가 null 이면 전체 앱)</summary>
    public void ShowAppPicker(string? accountId, Window? owner, string? intro = null)
    {
        var w = new AppPickerWindow(accountId, intro);
        if (owner != null) w.Show(owner); else w.Show();
    }

    /// <summary>계정 연결 도우미 열기</summary>
    public void ShowSetupGuide(Platform platform, Window? owner = null)
    {
        var w = new SetupGuideWindow(platform);
        if (owner != null) w.Show(owner); else w.Show();
    }

    public async Task CheckNowAsync()
    {
        if (IsChecking) return;
        IsChecking = true;
        LastError = null;
        Changed?.Invoke();
        if (_statusItem != null) _statusItem.Header = "확인 중…";

        try
        {
            var report = await Task.Run(() => Watcher.CheckAllAsync(Config, State));
            LastReport = report;
            _lastIntervalCheck = DateTime.Now;

            foreach (var e in report.Events) Unseen.Add($"{e.Platform}:{e.AppKey}");
            CatNews.AddRange(report.Events);

            // 알림: 3건까지는 개별, 그 이상은 묶어서
            if (report.Events.Count is > 0 and <= 3)
                foreach (var e in report.Events) OsIntegration.Notify(Messages.Title(e), Messages.Body(e));
            else if (report.Events.Count > 3)
                OsIntegration.Notify($"스토어 변경 {report.Events.Count}건",
                    string.Join("\n", report.Events.Select(e => $"{e.AppName} {Messages.PlatformName(e.Platform)}{Messages.TrackSuffix(e.Track)} {Messages.KindName(e)} {e.Version}")));

            if (!string.IsNullOrWhiteSpace(Config.SlackWebhookUrl))
                foreach (var e in report.Events)
                    try { await Messages.SendSlackAsync(Config.SlackWebhookUrl, e); }
                    catch (Exception ex) { LastError = ex.Message; }

            if (_statusItem != null)
                _statusItem.Header = $"마지막 확인 {DateTime.Now:MM/dd HH:mm}" +
                                     (report.Events.Count > 0 ? $" · 변경 {report.Events.Count}" : "") +
                                     (report.ErrorCount > 0 ? $" · 오류 {report.ErrorCount}" : "");

            // 변경이 있으면 창을 띄우는 대신 고양이 머리 위에 ! 가 뜬다 (클릭하면 말풍선)
        }
        catch (Exception e)
        {
            LastError = e.Message;
            if (_statusItem != null) _statusItem.Header = $"확인 실패: {e.Message}";
        }
        finally
        {
            IsChecking = false;
            Changed?.Invoke();
        }
    }
}
