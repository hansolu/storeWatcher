using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using StoreWatcher.Services;

namespace StoreWatcher.Views;

public partial class MainWindow : Window
{
    private static App A => App.Instance;
    private static AppConfig Cfg => A.Config;

    private string? _googleKeyJson;
    private string? _appleKeyP8;

    public MainWindow()
    {
        InitializeComponent();

        SortBox.SelectedIndex = Cfg.StatusSort == StatusSortMode.Name ? 1 : 0;
        SortBox.SelectionChanged += (_, _) =>
        {
            var mode = SortBox.SelectedIndex == 1 ? StatusSortMode.Name : StatusSortMode.Recent;
            if (mode == Cfg.StatusSort) return;
            Cfg.StatusSort = mode;
            A.SaveConfig(); // Changed → 목록 다시 그림
        };

        PlaceholderHelp.Text = "메시지 예약에 양식을 지정하면, 대상이 모두 올라갔을 때 아래 값으로 채워져요.\n" + MessageTemplate.Help;
        VersionText.Text = $"StoreWatcher v{typeof(App).Assembly.GetName().Version?.ToString(3)} · 설정 위치: {Storage.Dir}";
        LoadSettings();

        A.Changed += OnAppChanged;
        Closed += (_, _) => A.Changed -= OnAppChanged;
        Deactivated += (_, _) => A.Unseen.Clear(); // 창을 봤으면 NEW 해제

        RenderAll();
    }

    private void OnAppChanged() => Dispatcher.UIThread.Post(RenderDynamic);

    private void RenderAll()
    {
        RenderDynamic();
        RenderTemplates();
    }

    /// <summary>입력 중인 폼은 건드리지 않고 목록만 갱신</summary>
    private void RenderDynamic()
    {
        if (SkinBox.Tag is List<string> sids && SkinBox.SelectedIndex >= 0 && sids[SkinBox.SelectedIndex] != CatSkins.Resolve(Cfg)) SyncSkinBox();
        CheckButton.IsEnabled = !A.IsChecking;
        CheckButton.Content = A.IsChecking ? "확인 중…" : "지금 확인";
        LastCheckedText.Text = A.State.LastCheckedLocal is { } t ? $"마지막 확인: {t:yyyy-MM-dd HH:mm}" : "아직 확인 전";
        ErrorText.IsVisible = A.LastError != null;
        ErrorText.Text = A.LastError;
        TeamText.IsVisible = A.TeamImportMessage != null;
        TeamText.Text = A.TeamImportMessage;
        TeamText.Foreground = A.TeamImportFailed ? Brushes.OrangeRed : Brushes.SeaGreen;

        RenderStatus();
        RenderHistory();
        RenderReservations();
        RenderPickers();
        RenderAccounts();
    }

    // ═════════════ 공통 UI 헬퍼 ═════════════

    private static TextBlock Text(string s, double size = 12, IBrush? color = null, FontWeight weight = FontWeight.Normal)
    {
        var t = new TextBlock { Text = s, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        if (color != null) t.Foreground = color; // null 을 직접 넣으면 글자가 안 보여서, 색이 있을 때만 지정
        return t;
    }

    private static Button SmallButton(string label, Action onClick)
    {
        var b = new Button { Content = label, FontSize = 11, Padding = new(8, 2), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Border Card(Control child) => new() { Child = child, Classes = { "card" } };

    private static Border Badge(string text, IBrush bg) => new()
    {
        Background = bg, CornerRadius = new(4), Padding = new(5, 1), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeight.Bold },
    };

    private async Task CopyAsync(string text, string what)
    {
        if (Clipboard != null) await Clipboard.SetTextAsync(text);
        LastCheckedText.Text = $"'{what}' 복사됨";
    }

    private static string Rel(ReleaseInfo r) =>
        $"v{r.Version ?? "?"}" + (r.Build != null ? $" ({r.Build})" : "");

    // ═════════════ 현황 ═════════════

    private void RenderStatus()
    {
        StatusList.Children.Clear();
        var targets = Cfg.Targets.Where(t => t.Enabled).ToList();
        SortRow.IsVisible = targets.Count > 1;
        if (targets.Count == 0)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(0, 8, 0, 0) };
            if (Cfg.Targets.Count > 0)
            {
                // 앱은 있는데 모두 꺼져 있음 (팀 설정으로 받은 직후 등)
                StatusList.Children.Add(Text($"앱 {Cfg.Targets.Count}개가 있지만 모두 꺼져 있어요. 맡은 앱을 골라 켜세요.", 13));
                var pick = new Button { Content = "감시할 앱 고르기", Classes = { "accent" }, Margin = new(0, 8, 0, 0) };
                pick.Click += (_, _) => A.ShowAppPicker(null, this);
                StatusList.Children.Add(pick);
                return;
            }
            StatusList.Children.Add(Text("감시할 앱이 없어요. 연결 도우미로 개발자 계정을 연결하거나, '계정·앱' 탭에서 공개 스토어 앱을 추가하세요.", 13));
            var g = new Button { Content = "Google Play 연결 도우미", Classes = { "accent" } };
            g.Click += OnGoogleGuideClick;
            var ap = new Button { Content = "App Store 연결 도우미", Classes = { "accent" } };
            ap.Click += OnAppleGuideClick;
            buttons.Children.Add(g);
            buttons.Children.Add(ap);
            StatusList.Children.Add(buttons);
            return;
        }

        // 같은 게임도 AOS - A, iOS - A 로 따로 보여줌 (날짜가 플랫폼마다 달라서)
        foreach (var (t, last) in StatusOrder.Entries(Cfg, A.State, Cfg.StatusSort))
        {
            var body = new StackPanel { Spacing = 4 };
            var title = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
            var tag = new TextBlock
            {
                Text = Messages.PlatformTag(t.Platform),
                FontSize = 17,
                FontWeight = FontWeight.Bold,
                Foreground = new SolidColorBrush(Color.Parse(t.Platform == Platform.AppStore ? "#1F6FEB" : "#2E9E5B")),
                VerticalAlignment = VerticalAlignment.Center,
            };
            title.Children.Add(tag);
            var name = Text($"- {t.Name}", 15, weight: FontWeight.SemiBold);
            name.VerticalAlignment = VerticalAlignment.Center;
            name.Margin = new(6, 0, 0, 0);
            Grid.SetColumn(name, 1);
            title.Children.Add(name);
            var when = new TextBlock
            {
                Text = last is { } lu ? $"최근 업데이트 {lu:yyyy-MM-dd}" : "최근 업데이트 -",
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = last != null ? new SolidColorBrush(Color.Parse("#4A4A4A")) : Brushes.Gray,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(when, 2);
            title.Children.Add(when);
            body.Children.Add(title);

            var account = t.AccountId == null ? null : Cfg.Accounts.FirstOrDefault(a => a.Id == t.AccountId);
            var tracks = Watcher.TracksFor(t, account).ToList();
            foreach (var track in tracks) body.Children.Add(StatusRow(t, track, showDate: tracks.Count > 1));
            StatusList.Children.Add(Card(body));
        }
    }

    private Control StatusRow(WatchTarget t, string? track, bool showDate)
    {
        var key = Watcher.SnapshotKey(t, track);
        A.State.Snapshots.TryGetValue(key, out var snap);
        var result = A.LastReport?.Results.FirstOrDefault(r => r.SnapshotKey == key);

        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        var label = track == Watcher.TestFlightTrack ? "TestFlight"
            : Messages.PlatformName(t.Platform) + (track != null && track != "production" ? $"/{track}" : "");
        row.Children.Add(new TextBlock { Text = label, Width = 150, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });

        void Add(Control c) { c.Margin = new(0, 0, 8, 0); row.Children.Add(c); }

        var error = result?.Error;
        if (error != null && snap == null)
            Add(Text(ShortError(error), color: Brushes.OrangeRed));
        else if (snap == null)
            Add(Text("확인 전", color: Brushes.Gray));
        else if (!snap.Found)
            Add(Text("스토어에 없음 (미출시)", color: Brushes.Gray));
        else
        {
            var tf = track == Watcher.TestFlightTrack;
            if (snap.Live != null)
            {
                var detail = tf && snap.Live.Detail != null ? $" · {snap.Live.Detail}" : "";
                Add(Text($"{(tf ? "최신 빌드" : "공개")} {Rel(snap.Live)}{detail}", color: Brushes.SeaGreen));
            }
            else Add(Text(tf ? "사용할 수 있는 빌드 없음" : "공개된 버전 없음", color: Brushes.Gray));

            if (snap.Pending != null)
                Add(Text($"{(tf ? "베타 " : "진행 ")}{Messages.StateName(snap.Pending.State)} {Rel(snap.Pending)}",
                    color: snap.Pending.State == ReleaseState.Rejected ? Brushes.OrangeRed : Brushes.DodgerBlue));
        }

        // 조회가 막혀 대신 읽은 Play 공개 페이지가 다른(더 새) 버전이면 같이 보여줌
        if (A.State.PublicInfo.TryGetValue(key, out var pub) && pub.Live?.Version is { } pv
            && Watcher.CompareVersions(pv, snap?.Live?.Version) > 0)   // 기록보다 새 버전일 때만
            Add(Text($"공개 페이지 기준 v{pv}", color: Brushes.Teal));

        // 오류여도 마지막으로 확인한 값은 보여주고, 오류는 짧게 덧붙임 (전체 내용은 툴팁)
        if (error != null && snap != null) Add(Text("⚠ " + ShortError(error), 11, Brushes.DarkOrange));

        if (A.Unseen.Contains(t.Key)) Add(Badge("NEW", Brushes.SeaGreen));

        // 오른쪽 끝: 트랙이 여러 개일 때만 트랙별 최근 업데이트 날짜 (하나면 제목 줄 날짜와 같음)
        var line = new Grid { ColumnDefinitions = new("*,Auto") };
        row.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(row);
        if (showDate)
        {
            var last = StatusOrder.LastUpdate(t, track, A.State);
            var dateText = Text(last is { } ld ? ld.ToString("yyyy-MM-dd") : "-", 12, Brushes.Gray);
            dateText.VerticalAlignment = VerticalAlignment.Center;
            dateText.Margin = new(8, 0, 0, 0);
            Grid.SetColumn(dateText, 1);
            line.Children.Add(dateText);
        }

        var wrap = new Border { Child = line, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(wrap, t.AppKey + (snap?.ReleaseNotes is { Length: > 0 } n ? $"\n\n{n}" : "")
            + (error != null ? $"\n\n오류: {error}" : "") + "\n\n클릭: 스토어 페이지 열기");
        var url = snap?.Url;
        if (url != null) wrap.PointerPressed += (_, _) => OsIntegration.Open(url);
        return wrap;
    }

    /// <summary>오류 한 줄 요약: 응답 본문(JSON 등)은 빼고 앞부분만</summary>
    public static string ShortError(string error)
    {
        var cut = error.IndexOfAny(new[] { '{', '\n', '<' });
        var s = (cut > 0 ? error[..cut] : error).TrimEnd(' ', ':');
        return s.Length > 90 ? s[..90] + "…" : s;
    }

    private void RenderHistory()
    {
        HistoryList.Children.Clear();
        if (A.State.History.Count == 0)
        {
            HistoryList.Children.Add(Text("아직 감지된 변경이 없어요.", color: Brushes.Gray));
            return;
        }

        foreach (var e in A.State.History.Take(30))
        {
            var body = new StackPanel { Spacing = 3 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            head.Children.Add(Badge(Messages.KindName(e), e.Kind switch
            {
                EventKind.Registered or EventKind.Updated => Brushes.SeaGreen,
                EventKind.Rejected or EventKind.Removed => Brushes.OrangeRed,
                _ => Brushes.DodgerBlue,
            }));
            head.Children.Add(Text($"{e.AppName} · {Messages.PlatformName(e.Platform)}", 13, weight: FontWeight.SemiBold));
            body.Children.Add(head);
            body.Children.Add(new SelectableTextBlock { Text = Messages.Body(e), FontSize = 12, TextWrapping = TextWrapping.Wrap });

            var buttons = new WrapPanel();
            buttons.Children.Add(SmallButton("알림 내용 복사", () => _ = CopyAsync($"{Messages.Title(e)}\n{Messages.Body(e)}", "알림 내용")));
            foreach (var r in e.Reports)
                buttons.Children.Add(SmallButton($"📋 {r.TemplateName}", () => _ = CopyAsync(r.Text, r.TemplateName)));
            // 예약 없이도 아무 양식이나 이 이벤트로 채워서 복사
            foreach (var tpl in Cfg.Templates.Where(tp => e.Reports.All(r => r.TemplateName != tp.Name)))
                buttons.Children.Add(SmallButton($"{tpl.Name}로 채워 복사", () => _ = CopyAsync(Messages.Fill(tpl, e), tpl.Name)));
            foreach (var b in buttons.Children) b.Margin = new(0, 2, 6, 0);
            body.Children.Add(buttons);

            HistoryList.Children.Add(Card(body));
        }
    }

    private async void OnCheckClick(object? s, RoutedEventArgs e) => await A.CheckNowAsync();

    // ═════════════ 메시지 예약 ═════════════

    /// <summary>대상 앱/양식 체크박스 (선택 상태 유지)</summary>
    private void RenderPickers()
    {
        var checkedTargets = ResTargetPicker.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToHashSet();
        ResTargetPicker.Children.Clear();
        foreach (var t in Cfg.Targets.Where(t => t.Enabled).OrderBy(t => t.Name).ThenBy(t => t.Platform))
            ResTargetPicker.Children.Add(new CheckBox
            {
                Content = $"{t.Name} · {(t.Platform == Platform.GooglePlay ? "Android" : "iOS")}",
                Tag = t.Key, IsChecked = checkedTargets.Contains(t.Key), Margin = new(0, 0, 12, 0),
            });
        if (ResTargetPicker.Children.Count == 0)
            ResTargetPicker.Children.Add(Text("먼저 '계정·앱' 탭에서 앱을 추가하세요.", color: Brushes.Gray));

        var checkedTpl = ResTemplatePicker.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToHashSet();
        ResTemplatePicker.Children.Clear();
        foreach (var tpl in Cfg.Templates)
            ResTemplatePicker.Children.Add(new CheckBox
            {
                Content = tpl.Name, Tag = tpl.Id, IsChecked = checkedTpl.Contains(tpl.Id), Margin = new(0, 0, 12, 0),
            });
    }

    private void OnAddReservationClick(object? s, RoutedEventArgs e)
    {
        var keys = ResTargetPicker.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToList();
        if (keys.Count == 0)
        {
            ResMsg.Foreground = Brushes.OrangeRed;
            ResMsg.Text = "위에서 대상 앱을 하나 이상 체크해 주세요.";
            return;
        }

        var names = Cfg.Targets.Where(t => keys.Contains(t.Key))
            .GroupBy(t => t.Name)
            .Select(g => $"{g.Key}({string.Join("/", g.Select(t => t.Platform == Platform.GooglePlay ? "Android" : "iOS"))})");

        Cfg.Reservations.Add(new Reservation
        {
            TargetKeys = keys,
            TargetName = string.Join(", ", names),
            ExpectedVersion = string.IsNullOrWhiteSpace(ResVersionBox.Text) ? null : ResVersionBox.Text.Trim(),
            Trigger = ResTriggerBox.SelectedIndex == 1 ? ReservationTrigger.AnyChange : ReservationTrigger.Published,
            Memo = ResMemoBox.Text?.Trim() ?? "",
            PlatformMemos = new Dictionary<string, string>
            {
                [nameof(Platform.GooglePlay)] = ResAosMemoBox.Text?.Trim() ?? "",
                [nameof(Platform.AppStore)] = ResIosMemoBox.Text?.Trim() ?? "",
            },
            TemplateIds = ResTemplatePicker.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToList(),
        });
        ResMemoBox.Text = ResAosMemoBox.Text = ResIosMemoBox.Text = ResVersionBox.Text = "";
        foreach (var c in ResTargetPicker.Children.OfType<CheckBox>().Concat(ResTemplatePicker.Children.OfType<CheckBox>())) c.IsChecked = false;
        A.SaveConfig();
        ResMsg.Foreground = Brushes.SeaGreen;
        ResMsg.Text = "예약했어요. 아래 '대기 중'에서 볼 수 있어요.";
    }

    private void RenderReservations()
    {
        ResPendingList.Children.Clear();
        ResDoneList.Children.Clear();

        foreach (var r in Cfg.Reservations.OrderByDescending(r => r.CreatedAt))
        {
            var body = new StackPanel { Spacing = 3 };
            var head = new Grid { ColumnDefinitions = new("*,Auto") };
            var title = r.TargetName + (r.ExpectedVersion != null ? $" · v{r.ExpectedVersion}" : "") +
                        (r.Trigger == ReservationTrigger.AnyChange ? " · 심사 포함 모든 변경" : " · 새 버전마다");
            head.Children.Add(Text(title, 13, weight: FontWeight.SemiBold));
            var del = SmallButton("삭제", () => { Cfg.Reservations.Remove(r); A.SaveConfig(); });
            Grid.SetColumn(del, 1);
            head.Children.Add(del);
            body.Children.Add(head);
            if (!string.IsNullOrWhiteSpace(r.Memo)) body.Children.Add(Text(r.Memo));
            if (r.PlatformMemo(Platform.GooglePlay) is { } am) body.Children.Add(Text($"AOS: {am}"));
            if (r.PlatformMemo(Platform.AppStore) is { } im) body.Children.Add(Text($"iOS: {im}"));

            var progress = $"{r.FiredKeys.Count}/{r.TargetKeys.Count} 올라감 · 등록 {r.CreatedAt:MM/dd HH:mm}";
            body.Children.Add(Text(progress, 11, Brushes.Gray));
            foreach (var log in r.FiredLog) body.Children.Add(Text("✔ " + log, 11, Brushes.SeaGreen));

            // 보고문 복사: 지정한 양식(없으면 전체), 지금까지 올라간 결과 기준
            var tpls = r.TemplateIds.Select(id => Cfg.Templates.FirstOrDefault(t => t.Id == id)).OfType<MessageTemplate>().ToList();
            if (tpls.Count == 0) tpls = Cfg.Templates;
            var buttons = new WrapPanel();
            foreach (var tpl in tpls)
            {
                var label = r.TemplateIds.Contains(tpl.Id) ? $"📋 {tpl.Name}" : $"{tpl.Name}로 복사";
                var b = SmallButton(label, () => _ = CopyAsync(Messages.Fill(tpl, r), tpl.Name));
                b.Margin = new(0, 2, 6, 0);
                ToolTip.SetTip(b, r.Hits.Count == 0 ? "아직 올라간 결과가 없어요 (메모만 채워짐)" : Messages.Fill(tpl, r));
                buttons.Children.Add(b);
            }
            body.Children.Add(buttons);

            (r.Done ? ResDoneList : ResPendingList).Children.Add(Card(body));
        }

        if (ResPendingList.Children.Count == 0) ResPendingList.Children.Add(Text("대기 중인 예약이 없어요.", color: Brushes.Gray));
        if (ResDoneList.Children.Count == 0) ResDoneList.Children.Add(Text("-", color: Brushes.Gray));
    }

    // ═════════════ 보고 양식 ═════════════

    private void RenderTemplates()
    {
        TemplateList.Children.Clear();
        foreach (var tpl in Cfg.Templates)
        {
            var name = new TextBox { Text = tpl.Name, Watermark = "양식 이름" };
            var bodyBox = new TextBox { Text = tpl.Body, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 110 };
            var status = Text("", 11, Brushes.Gray);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            buttons.Children.Add(SmallButton("저장", () =>
            {
                tpl.Name = name.Text?.Trim() ?? "";
                tpl.Body = bodyBox.Text ?? "";
                A.SaveConfig();
                status.Text = "저장됨";
            }));
            buttons.Children.Add(SmallButton("최근 알림으로 채워 복사", () =>
            {
                var last = A.State.History.FirstOrDefault();
                _ = CopyAsync(Messages.Fill(bodyBox.Text ?? "", last), tpl.Name);
                status.Text = last == null ? "최근 알림이 없어 날짜만 채웠어요." : $"'{last.AppName} {last.Version}' 기준으로 복사됨";
            }));
            buttons.Children.Add(SmallButton("삭제", () =>
            {
                Cfg.Templates.Remove(tpl);
                foreach (var r in Cfg.Reservations) r.TemplateIds.Remove(tpl.Id);
                A.SaveConfig();
                RenderTemplates();
            }));
            buttons.Children.Add(status);

            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(name);
            body.Children.Add(bodyBox);
            body.Children.Add(buttons);
            TemplateList.Children.Add(Card(body));
        }
    }

    private void OnAddTemplateClick(object? s, RoutedEventArgs e)
    {
        Cfg.Templates.Add(new MessageTemplate { Name = "새 양식", Body = "[{앱}] {플랫폼} {종류}\n버전 {버전} / 빌드 {빌드} / {날짜}\n{메모}" });
        A.SaveConfig();
        RenderTemplates();
    }

    // ═════════════ 계정·앱 ═════════════

    private void RenderAccounts()
    {
        AccountList.Children.Clear();
        foreach (var a in Cfg.Accounts)
        {
            var count = Cfg.Targets.Count(t => t.AccountId == a.Id);
            var info = a.Platform == Platform.GooglePlay
                ? $"Google Play · {a.ServiceAccountEmail} · 트랙: {string.Join(",", a.Tracks)}"
                : $"App Store Connect · Key {a.KeyId}" + (a.WatchTestFlight ? " · TestFlight 포함" : "");

            var row = new Grid { ColumnDefinitions = new("*,Auto") };
            var left = new StackPanel();
            left.Children.Add(Text($"{a.DisplayName} (앱 {count}개)", 13, weight: FontWeight.SemiBold));
            left.Children.Add(Text(info, 11, Brushes.Gray));
            row.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (a.Platform == Platform.AppStore)
            {
                var tf = new CheckBox { Content = "TestFlight", IsChecked = a.WatchTestFlight, FontSize = 12 };
                ToolTip.SetTip(tf, "TestFlight 새 빌드 업로드와 베타 심사 상태도 알려줘요");
                tf.IsCheckedChanged += (_, _) =>
                {
                    a.WatchTestFlight = tf.IsChecked == true;
                    A.SaveConfig();
                    if (a.WatchTestFlight) _ = A.CheckNowAsync(); // 기준값 저장
                };
                right.Children.Add(tf);
            }
            right.Children.Add(SmallButton("감시할 앱 고르기", () => A.ShowAppPicker(a.Id, this)));
            right.Children.Add(SmallButton("앱 다시 불러오기", () => _ = SyncAccountAsync(a)));
            right.Children.Add(SmallButton("삭제", () =>
            {
                Cfg.Accounts.Remove(a);
                Cfg.Targets.RemoveAll(t => t.AccountId == a.Id);
                SecretStore.Delete(a.Id);
                A.SaveConfig();
            }));
            Grid.SetColumn(right, 1);
            row.Children.Add(right);
            AccountList.Children.Add(Card(row));
        }
        if (Cfg.Accounts.Count == 0)
        {
            var guide = new StackPanel { Spacing = 8 };
            guide.Children.Add(Text("연결된 계정이 없어요. 처음이면 연결 도우미를 따라 해 보세요. 필요한 페이지를 바로 열어 주고, 한 단계씩 안내해요.", 12));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var g = new Button { Content = "Google Play 연결 도우미", Classes = { "accent" } };
            g.Click += OnGoogleGuideClick;
            var ap = new Button { Content = "App Store 연결 도우미", Classes = { "accent" } };
            ap.Click += OnAppleGuideClick;
            buttons.Children.Add(g);
            buttons.Children.Add(ap);
            guide.Children.Add(buttons);
            guide.Children.Add(Text("계정 없이 공개 스토어 정보만 감시하려면 아래 '계정 없이 공개 스토어로 감시할 앱 추가'를 쓰세요.", 11, Brushes.Gray));
            AccountList.Children.Add(Card(guide));
        }

        TargetList.Children.Clear();
        if (Cfg.Targets.Count > 0)
        {
            var head = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new(0, 0, 0, 4) };
            head.Children.Add(Text($"{Cfg.Targets.Count}개 중 {Cfg.Targets.Count(t => t.Enabled)}개 감시 중 · 체크를 끄면 알림에서 빠져요", 11, Brushes.Gray));
            var pick = SmallButton("감시할 앱 고르기", () => A.ShowAppPicker(null, this));
            Grid.SetColumn(pick, 1);
            head.Children.Add(pick);
            TargetList.Children.Add(head);
        }
        foreach (var t in Cfg.Targets.OrderBy(t => t.Name).ThenBy(t => t.Platform))
        {
            var src = t.AccountId == null ? "공개 스토어" : Cfg.Accounts.FirstOrDefault(a => a.Id == t.AccountId)?.DisplayName ?? "계정 없음";
            var cb = new CheckBox
            {
                IsChecked = t.Enabled,
                Content = $"{t.Name} · {Messages.PlatformName(t.Platform)} · {t.AppKey} · {src}",
                FontSize = 12,
            };
            cb.IsCheckedChanged += (_, _) => { t.Enabled = cb.IsChecked == true; A.SaveConfig(); };

            var row = new Grid { ColumnDefinitions = new("*,Auto") };
            row.Children.Add(cb);
            var del = SmallButton("삭제", () => { Cfg.Targets.Remove(t); A.SaveConfig(); });
            if (t.AccountId != null) ToolTip.SetTip(del, "계정에서 불러온 앱은 '앱 다시 불러오기' 때 다시 추가돼요. 알림만 끄려면 체크를 해제하세요.");
            Grid.SetColumn(del, 1);
            row.Children.Add(del);
            TargetList.Children.Add(row);
        }
    }

    private async Task SyncAccountAsync(Account a)
    {
        AccountMsg.ClearValue(TextBlock.ForegroundProperty);
        AccountMsg.Text = $"'{a.DisplayName}' 앱 목록 불러오는 중…";
        try
        {
            var added = await Task.Run(() => Watcher.SyncAccountAsync(Cfg, a));
            A.SaveConfig();
            AccountMsg.Text = added > 0
                ? $"'{a.DisplayName}': 새 앱 {added}개 추가됨 · 원하지 않는 앱은 '감시할 앱 고르기'에서 체크를 끄세요"
                : $"'{a.DisplayName}': 새로 추가된 앱 없음";
            if (added > 0) await A.CheckNowAsync(); // 기준값 저장
        }
        catch (Exception ex)
        {
            AccountMsg.Foreground = Brushes.OrangeRed;
            AccountMsg.Text = $"실패: {ex.Message}";
        }
    }

    private async Task<string?> PickFileAsync(string title, string[] patterns, TextBlock pathLabel)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType(title) { Patterns = patterns }, FilePickerFileTypes.All },
        });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        pathLabel.Text = files[0].Name;
        return await reader.ReadToEndAsync();
    }

    private async void OnPickGoogleKeyClick(object? s, RoutedEventArgs e) =>
        _googleKeyJson = await PickFileAsync("서비스 계정 JSON 키", new[] { "*.json" }, GKeyPath) ?? _googleKeyJson;

    private async void OnPickAppleKeyClick(object? s, RoutedEventArgs e) =>
        _appleKeyP8 = await PickFileAsync("App Store Connect API 키 (.p8)", new[] { "*.p8" }, AKeyPath) ?? _appleKeyP8;

    private void OnGoogleGuideClick(object? s, RoutedEventArgs e) => A.ShowSetupGuide(Platform.GooglePlay, this);

    private void OnAppleGuideClick(object? s, RoutedEventArgs e) => A.ShowSetupGuide(Platform.AppStore, this);

    private async void OnAddGoogleClick(object? s, RoutedEventArgs e)
    {
        if (_googleKeyJson == null) { AccountMsg.Text = "JSON 키 파일을 선택하세요."; return; }
        try
        {
            var api = new GooglePlayApi(_googleKeyJson);
            var account = new Account
            {
                Platform = Platform.GooglePlay,
                DisplayName = string.IsNullOrWhiteSpace(GName.Text) ? api.ClientEmail : GName.Text.Trim(),
                ServiceAccountEmail = api.ClientEmail,
                Tracks = (GTracks.Text ?? "production").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            };
            await AddAccountAsync(account, _googleKeyJson);
            _googleKeyJson = null;
            GKeyPath.Text = "";
            GName.Text = "";
        }
        catch (Exception ex)
        {
            AccountMsg.Foreground = Brushes.OrangeRed;
            AccountMsg.Text = $"추가 실패: {ex.Message}";
        }
    }

    private async void OnAddAppleClick(object? s, RoutedEventArgs e)
    {
        if (_appleKeyP8 == null || string.IsNullOrWhiteSpace(AIssuer.Text) || string.IsNullOrWhiteSpace(AKeyId.Text))
        {
            AccountMsg.Text = "Issuer ID, Key ID, .p8 파일을 모두 입력하세요.";
            return;
        }
        try
        {
            _ = new AppStoreConnectApi(AIssuer.Text, AKeyId.Text, _appleKeyP8); // 키 형식 검증
            var account = new Account
            {
                Platform = Platform.AppStore,
                DisplayName = string.IsNullOrWhiteSpace(AName.Text) ? $"App Store ({AKeyId.Text.Trim()})" : AName.Text.Trim(),
                IssuerId = AIssuer.Text.Trim(),
                KeyId = AKeyId.Text.Trim(),
                WatchTestFlight = ATestFlight.IsChecked == true,
            };
            await AddAccountAsync(account, _appleKeyP8);
            _appleKeyP8 = null;
            AKeyPath.Text = "";
            AName.Text = AIssuer.Text = AKeyId.Text = "";
        }
        catch (Exception ex)
        {
            AccountMsg.Foreground = Brushes.OrangeRed;
            AccountMsg.Text = $"추가 실패: {ex.Message}";
        }
    }

    private async Task AddAccountAsync(Account account, string secret)
    {
        AccountMsg.ClearValue(TextBlock.ForegroundProperty);
        AccountMsg.Text = "연결 확인 중…";
        try
        {
            var added = await A.AddAccountAsync(account, secret);
            AccountMsg.Text = $"'{account.DisplayName}' 연결됨 · 앱 {added}개 추가";
            if (Cfg.Targets.Count(t => t.AccountId == account.Id) > 1)
                A.ShowAppPicker(account.Id, this, $"'{account.DisplayName}'에서 앱 {Cfg.Targets.Count(t => t.AccountId == account.Id)}개를 불러왔어요.");
        }
        catch (Exception ex) when (SetupHelp.Explain(account.Platform, ex) is { } hint)
        {
            throw new Exception($"{hint}\n(원래 오류: {ex.Message})", ex);
        }
    }

    private async void OnAddPublicClick(object? s, RoutedEventArgs e)
    {
        var android = PAndroid.Text?.Trim();
        var ios = PIos.Text?.Trim();
        if (string.IsNullOrEmpty(android) && string.IsNullOrEmpty(ios)) return;
        var name = string.IsNullOrWhiteSpace(PName.Text) ? (android ?? ios)! : PName.Text.Trim();

        if (!string.IsNullOrEmpty(android) && Cfg.Targets.All(t => t.Key != $"{Platform.GooglePlay}:{android}"))
            Cfg.Targets.Add(new WatchTarget { Platform = Platform.GooglePlay, AppKey = android, Name = name });
        if (!string.IsNullOrEmpty(ios) && Cfg.Targets.All(t => t.Key != $"{Platform.AppStore}:{ios}"))
            Cfg.Targets.Add(new WatchTarget { Platform = Platform.AppStore, AppKey = ios, Name = name });

        A.SaveConfig();
        PName.Text = PAndroid.Text = PIos.Text = "";
        await A.CheckNowAsync();
    }

    // ═════════════ 설정 ═════════════

    private bool _skinSyncing;

    /// <summary>스킨 선택 상자를 설정값에 맞춤 (고양이 메뉴에서 바꿔도 따라오게)</summary>
    private void SyncSkinBox()
    {
        _skinSyncing = true;
        var ids = CatSkins.BuiltIn.Select(b => b.Id).ToList();
        if (CatSkins.IsUsableFolder(Cfg.CatSkinFolder)) ids.Add(CatSkins.Custom);
        SkinBox.ItemsSource = ids.Select(CatSkins.Label).ToList();
        SkinBox.Tag = ids;
        SkinBox.SelectedIndex = Math.Max(0, ids.IndexOf(CatSkins.Resolve(Cfg)));
        _skinSyncing = false;
    }

    private void OnSkinChanged(object? s, SelectionChangedEventArgs e)
    {
        if (_skinSyncing || SkinBox.Tag is not List<string> ids || SkinBox.SelectedIndex < 0) return;
        var id = ids[SkinBox.SelectedIndex];
        if (id == CatSkins.Resolve(Cfg)) return;
        A.SetCatSkin(id);
        SkinMsg.ClearValue(TextBlock.ForegroundProperty);
        SkinMsg.Text = $"캐릭터를 '{CatSkins.Label(id)}'(으)로 바꿨어요.";
    }

    private async void OnPickSkinFolderClick(object? s, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "고양이 그림 폴더 선택", AllowMultiple = false });
        var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (path == null) return;
        if (!CatSkins.IsUsableFolder(path))
        {
            SkinMsg.Foreground = Brushes.OrangeRed;
            SkinMsg.Text = $"이 폴더에 idle_0.png 가 없어요. 평소 모습 그림을 idle_0.png 로 넣어 주세요. ({path})";
            return;
        }
        Cfg.CatSkinFolder = path;
        A.SetCatSkin(CatSkins.Custom);
        SyncSkinBox();
        var missing = CatSkins.MissingFrames(path);
        SkinMsg.ClearValue(TextBlock.ForegroundProperty);
        SkinMsg.Text = "내 그림으로 바꿨어요." + (missing.Count > 0 ? $" 없는 그림({string.Join(", ", missing)})은 비슷한 그림으로 대신해요." : "");
    }

    public void ShowSettingsTab() => Tabs.SelectedItem = SettingsTab;

    private void LoadSettings()
    {
        SyncSkinBox();
        SkinBox.SelectionChanged += OnSkinChanged;
        SLogin.IsChecked = OsIntegration.IsLaunchAtLoginEnabled;
        SLogin.IsCheckedChanged += OnLoginToggled;
        SDaily.IsChecked = Cfg.DailyCheck;
        SReview.IsChecked = Cfg.NotifyReviewChanges;
        STop.IsChecked = Cfg.AlwaysOnTop;
        SInterval.Value = Cfg.IntervalHours;
        SCountry.Text = Cfg.Country;
        SLang.Text = Cfg.Lang;
        SSlack.Text = Cfg.SlackWebhookUrl;
    }

    /// <summary>자동 실행 스위치는 저장 버튼 없이 바로 적용</summary>
    private void OnLoginToggled(object? s, RoutedEventArgs e)
    {
        var on = SLogin.IsChecked == true;
        if (on == OsIntegration.IsLaunchAtLoginEnabled) return;
        try
        {
            OsIntegration.SetLaunchAtLogin(on);
            SLoginMsg.Text = on
                ? "켰어요. 다음에 컴퓨터를 켜고 로그인하면 같이 켜져요."
                : "껐어요. 컴퓨터를 켜도 자동으로 켜지지 않아요.";
        }
        catch (Exception ex)
        {
            SLoginMsg.Text = $"바꾸지 못했어요: {ex.Message}";
            SLogin.IsCheckedChanged -= OnLoginToggled;
            SLogin.IsChecked = OsIntegration.IsLaunchAtLoginEnabled;
            SLogin.IsCheckedChanged += OnLoginToggled;
        }
    }

    private void OnSaveSettingsClick(object? s, RoutedEventArgs e)
    {
        try
        {
            Cfg.DailyCheck = SDaily.IsChecked == true;
            Cfg.NotifyReviewChanges = SReview.IsChecked == true;
            Cfg.AlwaysOnTop = STop.IsChecked == true;
            Cfg.IntervalHours = (int)(SInterval.Value ?? 0);
            Cfg.Country = string.IsNullOrWhiteSpace(SCountry.Text) ? "kr" : SCountry.Text.Trim().ToLowerInvariant();
            Cfg.Lang = string.IsNullOrWhiteSpace(SLang.Text) ? "ko" : SLang.Text.Trim().ToLowerInvariant();
            Cfg.SlackWebhookUrl = string.IsNullOrWhiteSpace(SSlack.Text) ? null : SSlack.Text.Trim();
            Topmost = Cfg.AlwaysOnTop;
            A.SaveConfig();
            SettingsMsg.Foreground = Brushes.SeaGreen;
            SettingsMsg.Text = "저장됨";
        }
        catch (Exception ex)
        {
            SettingsMsg.Foreground = Brushes.OrangeRed;
            SettingsMsg.Text = $"저장 실패: {ex.Message}";
        }
    }

    private void OnSlackGuideClick(object? s, RoutedEventArgs e)
    {
        var w = SetupGuideWindow.ForSlack();
        w.Closed += (_, _) =>
        {
            if (w.SavedSlackUrl == null) return;
            SSlack.Text = w.SavedSlackUrl;
            SettingsMsg.Foreground = Brushes.SeaGreen;
            SettingsMsg.Text = "Slack 연결됨. 이제 알림이 Slack 채널로도 가요.";
        };
        w.Show(this);
    }

    private async void OnSlackTestClick(object? s, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SSlack.Text))
        {
            SettingsMsg.Foreground = Brushes.OrangeRed;
            SettingsMsg.Text = "Slack 주소가 비어 있어요. 주소가 없다면 'Slack 연결 도우미'를 눌러 보세요.";
            return;
        }
        try
        {
            await Messages.PostSlackAsync(SSlack.Text.Trim(), ":white_check_mark: StoreWatcher 연결 테스트");
            SettingsMsg.Foreground = Brushes.SeaGreen;
            SettingsMsg.Text = "Slack 전송 성공";
        }
        catch (Exception ex)
        {
            SettingsMsg.Foreground = Brushes.OrangeRed;
            SettingsMsg.Text = SetupHelp.ExplainSlack(ex);
        }
    }

    private async void OnExportTeamClick(object? s, RoutedEventArgs e)
    {
        var bundle = TeamConfig.Create(Cfg, SecretStore.Get, out var missing);
        if (bundle.Accounts.Count == 0 && bundle.Targets.Count == 0)
        {
            TeamMsg.Foreground = Brushes.OrangeRed;
            TeamMsg.Text = "내보낼 계정이나 앱이 없어요. 먼저 계정을 연결하세요.";
            return;
        }
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "팀 설정 파일 저장",
            SuggestedFileName = TeamConfig.FileName,
            DefaultExtension = "storewatcher",
        });
        if (file == null) return;
        await using (var stream = await file.OpenWriteAsync())
        await using (var w = new StreamWriter(stream))
            await w.WriteAsync(TeamConfig.Serialize(bundle));

        TeamMsg.ClearValue(TextBlock.ForegroundProperty);
        TeamMsg.Text = $"저장했어요: {file.Name} · 계정 {bundle.Accounts.Count}개, 앱 {bundle.Targets.Count}개" +
                       (missing.Count > 0 ? $"\n키를 읽지 못해 빠진 계정: {string.Join(", ", missing)}" : "") +
                       "\n이 파일에는 계정 키가 그대로 들어 있어요. 팀 밖으로 공유하지 마세요.";
    }

    private void OnOpenFolderClick(object? s, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Storage.Dir);
        OsIntegration.Open(Storage.Dir);
    }
}
