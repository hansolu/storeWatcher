using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using StoreWatcher.Services;

namespace StoreWatcher.Views;

/// <summary>
/// 화면에 상주하는 고양이. 알릴 게 생기면 머리 위에 ! 가 뜨고, 클릭하면 말풍선으로 알려준다.
/// 그림은 Assets/Cat/*.png (scripts/cat_sprites.py 로 생성, 같은 이름으로 교체 가능).
/// </summary>
public partial class CatWindow : Window
{
    private enum Mood { Idle, Sleep, Alert, Happy }

    private const double CatWidth = 136;
    private const double HeadCenter = 60;
    private static readonly TimeSpan SleepAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BubbleTimeout = TimeSpan.FromSeconds(15);

    private static App A => App.Instance;

    private readonly Dictionary<string, Bitmap> _frames = new();
    private string _frame = "idle_0";
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Random _rng = new();

    private int _tick;
    private int _nextBlink = 40;

    // 걷기 (걷는 그림이 있는 캐릭터만): 집(_anchor)에서 잠깐 나갔다가 돌아옴
    private bool _canWalk;
    private double _walkOffset;   // 화면 px, 집 기준
    private double _walkTarget;   // 이번에 갈 곳 (0 = 집으로 돌아가는 중)
    private int _walkDir;         // -1 왼쪽, +1 오른쪽, 0 멈춤
    private int _nextWalk = 300;
    private const double WalkSpeed = 2; // 논리 px / 100ms
    private DateTime _lastTouch = DateTime.Now;
    private DateTime _bubbleOpenedAt;

    // 고양이 발밑 가운데 (화면 좌표, 픽셀). 말풍선이 열려 창 크기가 바뀌어도 고양이는 제자리에.
    private PixelPoint _anchor;
    private bool _alignRight;

    // 클릭/드래그 구분
    private bool _pressed;
    private bool _dragging;
    private PixelPoint _pressScreen;
    private PixelPoint _pressAnchor;

    public CatWindow()
    {
        InitializeComponent();

        ReloadSkin();

        CatArea.PointerPressed += OnCatPressed;
        CatArea.PointerMoved += OnCatMoved;
        CatArea.PointerReleased += OnCatReleased;

        _timer.Tick += (_, _) => Animate();
        Opened += (_, _) =>
        {
            _anchor = LoadAnchor();
            Reposition();
            // macOS는 창 크기가 정해지기 전에 옮기면 창 높이만큼 위에 놓인다.
            // 크기가 자리 잡은 뒤 한 번 더 맞춰서, 말풍선을 열 때 고양이가 내려가 보이지 않게 한다.
            DispatcherTimer.RunOnce(Reposition, TimeSpan.FromMilliseconds(300));
            Screens.Changed += OnScreensChanged;
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            Screens.Changed -= OnScreensChanged;
            A.Changed -= OnAppChanged;
        };
        A.Changed += OnAppChanged;
    }

    // ═════════════ 위치 ═════════════

    private PixelPoint LoadAnchor()
    {
        _awayFromHome = false;
        var cfg = A.Config;
        if (cfg.CatX is { } x && cfg.CatY is { } y)
        {
            var p = new PixelPoint(x, y);
            if (OnSomeScreen(p)) return p;
            _awayFromHome = true; // 저장된 자리가 있던 화면이 지금 없음
        }
        return DefaultAnchor();
    }

    private bool OnSomeScreen(PixelPoint p) =>
        Screens.All.Any(s => s.WorkingArea.Contains(new PixelPoint(p.X, p.Y - 1)));

    // 저장된 자리 대신 기본 자리에 와 있는지 (모니터를 다시 꽂으면 원래 자리로 돌아가려고)
    private bool _awayFromHome;

    private void OnScreensChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(KeepOnScreen);

    /// <summary>
    /// 켜져 있는 동안 모니터를 빼거나 배치를 바꾸면 고양이가 화면 밖에 남는다.
    /// 그럴 땐 주 화면으로 데려오고, 원래 화면이 돌아오면 저장된 자리로 보낸다. 저장된 자리는 건드리지 않음.
    /// </summary>
    private void KeepOnScreen()
    {
        if (_pressed || !IsVisible) return;
        if (!OnSomeScreen(_anchor) || _awayFromHome)
        {
            var home = LoadAnchor();
            if (home == _anchor) return;
            StopWalk(goHome: false);
            _anchor = home;
            Reposition();
        }
    }

    private PixelPoint DefaultAnchor()
    {
        var wa = (Screens.Primary ?? Screens.All.FirstOrDefault())?.WorkingArea ?? new PixelRect(0, 0, 1280, 800);
        var s = DesktopScaling;
        return new PixelPoint(wa.Right - (int)(110 * s), wa.Bottom - (int)(4 * s));
    }

    /// <summary>주 화면 오른쪽 아래로 고양이를 다시 불러온다 (화면 밖으로 사라졌을 때).</summary>
    public void ResetPosition()
    {
        _anchor = DefaultAnchor();
        SaveAnchor();
        Reposition();
    }

    private void SaveAnchor()
    {
        _awayFromHome = false;
        A.Config.CatX = _anchor.X;
        A.Config.CatY = _anchor.Y;
        Storage.Save(A.Config);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && IsVisible) Reposition();
    }

    /// <summary>현재 창 크기에 맞춰, 고양이 발밑이 _anchor 에 오도록 창을 옮긴다.</summary>
    private void Reposition()
    {
        var s = DesktopScaling;
        var w = (int)Math.Ceiling(ClientSize.Width * s);
        var h = (int)Math.Ceiling(ClientSize.Height * s);
        var cat = (int)(CatWidth * s);

        // 화면 오른쪽 절반에 있으면 말풍선을 왼쪽으로 펼친다 (화면 밖으로 안 나가게)
        var screen = Screens.ScreenFromPoint(_anchor) ?? Screens.Primary;
        _alignRight = screen != null && _anchor.X > screen.WorkingArea.X + screen.WorkingArea.Width / 2;
        var align = _alignRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        CatArea.HorizontalAlignment = align;
        Bubble.HorizontalAlignment = align;
        BubbleTail.HorizontalAlignment = align;
        // 꼬리는 고양이 머리 가운데(그림 왼쪽에서 60px)를 가리킴
        BubbleTail.Margin = _alignRight ? new Thickness(0, -2, CatWidth - HeadCenter - 9, 0) : new Thickness(HeadCenter - 9, -2, 0, 0);

        var x = (_alignRight ? _anchor.X + cat / 2 - w : _anchor.X - cat / 2) + (int)_walkOffset;
        Position = new PixelPoint(x, _anchor.Y - h);
    }

    // ═════════════ 클릭 / 드래그 ═════════════

    private PixelPoint ScreenPoint(PointerEventArgs e) => this.PointToScreen(e.GetPosition(this));

    private void OnCatPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(CatArea).Properties.IsLeftButtonPressed) return;
        if (_walkOffset != 0 || _walkDir != 0)
        {
            // 걷다가 잡히면 그 자리가 새 집
            _anchor = new PixelPoint(_anchor.X + (int)_walkOffset, _anchor.Y);
            StopWalk(goHome: false);
        }
        _pressed = true;
        _dragging = false;
        _pressScreen = ScreenPoint(e);
        _pressAnchor = _anchor;
        e.Pointer.Capture(CatArea);
    }

    private void OnCatMoved(object? sender, PointerEventArgs e)
    {
        if (!_pressed) return;
        var p = ScreenPoint(e);
        var dx = p.X - _pressScreen.X;
        var dy = p.Y - _pressScreen.Y;
        if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < 6 * DesktopScaling) return;
        _dragging = true;
        _anchor = new PixelPoint(_pressAnchor.X + dx, _pressAnchor.Y + dy);
        Reposition();
    }

    private void OnCatReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        e.Pointer.Capture(null);
        _lastTouch = DateTime.Now;
        if (_dragging)
        {
            _dragging = false;
            SaveAnchor();
            return;
        }
        if (Bubble.IsVisible) CloseBubble();
        else OpenBubble();
    }

    // ═════════════ 스킨 ═════════════

    /// <summary>말끝 울음소리 (고양이 "냥", 강아지 " 멍")</summary>
    private string Sound => CatSkins.IsDog(CatSkins.Resolve(A.Config)) ? " 멍" : "냥";

    /// <summary>설정의 스킨으로 그림을 다시 읽음 (내 그림 폴더에 없는 그림은 비슷한 그림으로)</summary>
    public void ReloadSkin()
    {
        var skin = CatSkins.Resolve(A.Config);
        var old = _frames.Values.ToList();
        foreach (var name in CatSkins.Frames)
        {
            Bitmap? bmp = null;
            if (skin == CatSkins.Custom && CatSkins.CustomFile(A.Config.CatSkinFolder!, name) is { } path)
            {
                try { bmp = new Bitmap(path); } catch { /* 깨진 그림 → 기본 */ }
            }
            bmp ??= new Bitmap(AssetLoader.Open(new Uri(
                $"avares://StoreWatcher/Assets/Cat/{(skin == CatSkins.Custom ? CatSkins.Default : skin)}/{name}.png")));
            _frames[name] = bmp;
        }
        // 걷기 그림 (모두 있을 때만 걸어 다님)
        var folder = skin == CatSkins.Custom ? A.Config.CatSkinFolder! : null;
        Uri WalkUri(string n) => new($"avares://StoreWatcher/Assets/Cat/{skin}/{n}.png");
        _canWalk = folder != null
            ? CatSkins.WalkFrames.All(n => File.Exists(Path.Combine(folder, n + ".png")))
            : CatSkins.WalkFrames.All(n => AssetLoader.Exists(WalkUri(n)));
        foreach (var n in CatSkins.WalkFrames) _frames.Remove(n);
        if (_canWalk)
            foreach (var n in CatSkins.WalkFrames)
            {
                try { _frames[n] = folder != null ? new Bitmap(Path.Combine(folder, n + ".png")) : new Bitmap(AssetLoader.Open(WalkUri(n))); }
                catch { _canWalk = false; }
            }
        if (!_canWalk) StopWalk(goHome: true);
        Marker.Margin = new Thickness(CatSkins.MarkerX(skin), 0, 0, 0);

        // 픽셀아트는 선명하게, 내 그림(큰 그림을 줄여 보여줌)은 부드럽게
        RenderOptions.SetBitmapInterpolationMode(CatImage,
            skin == CatSkins.Custom ? BitmapInterpolationMode.HighQuality : BitmapInterpolationMode.None);
        CatImage.Source = _frames[_frame];
        foreach (var b in old) b.Dispose();
        BuildSkinMenu(skin);
    }

    private void BuildSkinMenu(string current)
    {
        SkinMenu.Items.Clear();
        void Add(string id)
        {
            var item = new MenuItem { Header = CatSkins.Label(id), ToggleType = MenuItemToggleType.Radio, IsChecked = id == current, GroupName = "skin" };
            item.Click += (_, _) => A.SetCatSkin(id);
            SkinMenu.Items.Add(item);
        }
        foreach (var (id, _) in CatSkins.BuiltIn) Add(id);
        if (CatSkins.IsUsableFolder(A.Config.CatSkinFolder)) Add(CatSkins.Custom);
        SkinMenu.Items.Add(new Separator());
        var more = new MenuItem { Header = "내 그림으로 바꾸기…" };
        more.Click += (_, _) => A.ShowSettings();
        SkinMenu.Items.Add(more);
    }

    private void OnMenuCheck(object? sender, RoutedEventArgs e) => _ = A.CheckNowAsync();
    private void OnMenuSettings(object? sender, RoutedEventArgs e) => A.ShowWindow();
    private void OnMenuQuit(object? sender, RoutedEventArgs e) => A.Quit();

    // ═════════════ 말풍선 ═════════════

    private void OpenBubble()
    {
        FillBubble();
        // 보여준 소식은 다 전달한 것으로
        A.CatNews.Clear();
        Bubble.IsVisible = true;
        _bubbleOpenedAt = DateTime.Now;
    }

    private void CloseBubble()
    {
        Bubble.IsVisible = false;
        _lastTouch = DateTime.Now;
    }

    private void OnAppChanged() => Dispatcher.UIThread.Post(() =>
    {
        // 말풍선이 "확인 중"을 보여주고 있었다면 결과로 바꿔준다
        if (Bubble.IsVisible && _shownChecking && !A.IsChecking) OpenBubble();
        else if (Bubble.IsVisible && A.IsChecking) FillBubble();
    });

    private bool _shownChecking;

    private void FillBubble()
    {
        BubbleBody.Children.Clear();
        BubbleButtons.Children.Clear();
        _shownChecking = A.IsChecking;

        var news = A.CatNews.ToList();
        if (news.Count > 0)
        {
            Line($"새 소식이 {news.Count}개 있어요!", bold: true, size: 14);
            foreach (var e in news.Take(4))
            {
                Line($"{e.AppName} · {Messages.OsName(e.Platform)}{Messages.TrackSuffix(e.Track)}", bold: true, top: 4);
                var kind = Messages.KindName(e);
                var ver = e.Kind == EventKind.Updated && !string.IsNullOrEmpty(e.PreviousVersion) && e.PreviousVersion != e.Version
                    ? $"{e.PreviousVersion} → {e.Version}"
                    : e.Version;
                Line(string.IsNullOrWhiteSpace(ver) ? kind : $"{kind} · {ver}");
                if (!string.IsNullOrWhiteSpace(e.Memo)) Line(e.Memo!, dim: true);
            }
            if (news.Count > 4) Line($"외 {news.Count - 4}개 더 있어요", dim: true, top: 4);
            // 말풍선에 다 못 보여줘도 복사는 전부 (메모·보고문 포함)
            CopyButton("전체 복사", Messages.FullText(news));
            if (news.Any(e => e.Reports.Count > 0)) CopyButton("보고문 복사", Messages.ReportsText(news));
            ButtonFor("자세히 보기", () => { CloseBubble(); A.ShowWindow(); });
        }
        else if (A.IsChecking)
        {
            Line("스토어 보고 오는 중이에요…", bold: true);
            Line($"잠깐만 기다려 주세요{Sound}", dim: true);
        }
        else
        {
            string[] calm = [$"새 소식은 없어요. {Sound.Trim()}", "다 잘 올라가 있어요!", "조용한 하루예요~", "변한 건 없어요. 제가 지켜볼게요"];
            Line(calm[_rng.Next(calm.Length)], bold: true);
            Line(A.State.LastCheckedLocal is { } t ? $"마지막 확인 {t:MM/dd HH:mm}" : "아직 확인 전이에요", dim: true);
            if (A.LastError != null) Line($"확인하다 문제가 있었어요: {A.LastError}", dim: true, color: "#C0392B");
            ButtonFor("지금 확인", () => { _ = A.CheckNowAsync(); FillBubble(); });
            ButtonFor("설정", () => { CloseBubble(); A.ShowWindow(); });
        }
    }

    private void Line(string text, bool bold = false, bool dim = false, double size = 12.5, double top = 0, string? color = null)
    {
        BubbleBody.Children.Add(new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = new SolidColorBrush(Color.Parse(color ?? (dim ? "#8A766E" : "#4A342E"))),
            Margin = new Thickness(0, top, 0, 0),
        });
    }

    private Button ButtonFor(string text, Action onClick)
    {
        var b = new Button { Content = text, Classes = { "bubble" }, Margin = new Thickness(0, 2, 6, 2) };
        b.Click += (_, _) => { _lastTouch = DateTime.Now; onClick(); };
        BubbleButtons.Children.Add(b);
        return b;
    }

    /// <summary>누르면 text 를 클립보드에 넣고 잠깐 "복사됨 ✓" 으로 바뀌는 버튼</summary>
    private void CopyButton(string label, string text)
    {
        Button? b = null;
        b = ButtonFor(label, async () =>
        {
            if (Clipboard == null) return;
            await Clipboard.SetTextAsync(text);
            _bubbleOpenedAt = DateTime.Now; // 복사하고 바로 닫히지 않게
            b!.Content = "복사됨 ✓";
            await Task.Delay(1500);
            b.Content = label;
        });
    }

    // ═════════════ 애니메이션 (100ms 마다) ═════════════

    /// <summary>걷는 중이면 이번 그림, 아니면 null. 가끔 집에서 나갔다가 돌아옴</summary>
    private string? Walk()
    {
        if (!_canWalk || _pressed || A.IsChecking) return null;
        if (_walkDir == 0)
        {
            if (_tick < _nextWalk) return null;
            // 화면 가장자리 쪽으로는 안 감
            var s = DesktopScaling;
            var screen = Screens.ScreenFromPoint(_anchor) ?? Screens.Primary;
            var dist = (60 + _rng.Next(100)) * s;
            var dir = _rng.Next(2) == 0 ? -1 : 1;
            if (screen != null)
            {
                var wa = screen.WorkingArea;
                if (_anchor.X - dist - CatWidth * s < wa.X) dir = 1;
                else if (_anchor.X + dist + CatWidth * s > wa.Right) dir = -1;
            }
            _walkDir = dir;
            _walkTarget = dir * dist;
        }

        _walkOffset += _walkDir * WalkSpeed * DesktopScaling;
        var arrived = _walkDir < 0 ? _walkOffset <= _walkTarget : _walkOffset >= _walkTarget;
        if (arrived)
        {
            if (_walkTarget != 0) { _walkTarget = 0; _walkDir = -_walkDir; } // 돌아서 집으로
            else { StopWalk(goHome: true); return null; }
        }
        // 그림은 왼쪽을 봄 → 오른쪽으로 갈 땐 뒤집기
        CatImage.RenderTransform = _walkDir > 0 ? new ScaleTransform(-1, 1) : null;
        Reposition();
        return CatSkins.WalkFrames[_tick / 2 % 4];
    }

    private void StopWalk(bool goHome)
    {
        var moved = _walkOffset != 0;
        _walkDir = 0;
        _walkTarget = 0;
        _walkOffset = 0;
        _nextWalk = _tick + 450 + _rng.Next(900); // 45초 ~ 2분 15초 뒤 또
        CatImage.RenderTransform = null;
        if (goHome && moved) Reposition();
    }

    private Mood CurrentMood()
    {
        if (Bubble.IsVisible) return Mood.Happy;
        if (A.CatNews.Count > 0) return Mood.Alert;
        if (A.IsChecking) return Mood.Idle;
        return DateTime.Now - _lastTouch > SleepAfter ? Mood.Sleep : Mood.Idle;
    }

    private void Animate()
    {
        _tick++;
        // 화면 변경 알림을 놓쳐도 5초마다 한 번 화면 안에 있는지 확인
        if (_tick % 50 == 0) KeepOnScreen();

        if (Bubble.IsVisible && !Bubble.IsPointerOver && !CatArea.IsPointerOver &&
            DateTime.Now - _bubbleOpenedAt > BubbleTimeout)
            CloseBubble();

        var mood = CurrentMood();
        if (mood != Mood.Idle && (_walkDir != 0 || _walkOffset != 0)) StopWalk(goHome: true);
        string frame;
        switch (mood)
        {
            case Mood.Sleep:
                frame = _tick / 10 % 2 == 0 ? "sleep_0" : "sleep_1";
                break;
            case Mood.Alert:
                // 깡충깡충 3번 뛰고 잠깐 쉬기
                var t = _tick % 24;
                frame = t < 12 && t / 2 % 2 == 1 ? "alert_1" : "alert_0";
                break;
            case Mood.Happy:
                frame = _tick / 5 % 2 == 0 ? "happy_0" : "happy_1";
                break;
            default:
                if (Walk() is { } walkFrame) { frame = walkFrame; break; }
                // 꼬리 살랑 + 가끔 눈 깜빡
                frame = _tick % 20 < 14 ? "idle_0" : "idle_1";
                if (_tick >= _nextBlink)
                {
                    frame = "blink";
                    if (_tick >= _nextBlink + 1) _nextBlink = _tick + 30 + _rng.Next(40);
                }
                break;
        }
        _frame = frame;
        CatImage.Source = _frames[frame];

        // 머리 위 표시: 소식(!) / 확인 중(…)
        var showMarker = mood == Mood.Alert || (A.IsChecking && mood != Mood.Happy);
        Marker.IsVisible = showMarker;
        if (showMarker)
        {
            var checking = mood != Mood.Alert;
            MarkerText.Text = checking ? "…" : "!";
            Marker.Background = new SolidColorBrush(Color.Parse(checking ? "#9AA8BD" : "#F25C54"));
            // 고양이가 뛸 때 같이 들썩
            Marker.Margin = new Thickness(100, frame == "alert_1" ? 0 : 6, 0, 0);
        }

        Zzz.IsVisible = mood == Mood.Sleep;
        if (Zzz.IsVisible)
        {
            var z = _tick / 7 % 3;
            Zzz.Text = z switch { 0 => "z", 1 => "z z", _ => "z z Z" };
            Zzz.Margin = new Thickness(102, 10 - z * 3, 0, 0);
        }
    }
}
