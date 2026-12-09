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
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Random _rng = new();

    private int _tick;
    private int _nextBlink = 40;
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

        foreach (var name in new[] { "idle_0", "idle_1", "blink", "sleep_0", "sleep_1", "alert_0", "alert_1", "happy_0", "happy_1" })
            _frames[name] = new Bitmap(AssetLoader.Open(new Uri($"avares://StoreWatcher/Assets/Cat/{name}.png")));
        CatImage.Source = _frames["idle_0"];

        CatArea.PointerPressed += OnCatPressed;
        CatArea.PointerMoved += OnCatMoved;
        CatArea.PointerReleased += OnCatReleased;

        _timer.Tick += (_, _) => Animate();
        Opened += (_, _) =>
        {
            _anchor = LoadAnchor();
            Reposition();
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            A.Changed -= OnAppChanged;
        };
        A.Changed += OnAppChanged;
    }

    // ═════════════ 위치 ═════════════

    private PixelPoint LoadAnchor()
    {
        var cfg = A.Config;
        if (cfg.CatX is { } x && cfg.CatY is { } y)
        {
            var p = new PixelPoint(x, y);
            if (Screens.All.Any(s => s.WorkingArea.Contains(new PixelPoint(x, y - 1)))) return p;
        }
        return DefaultAnchor();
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

        var x = _alignRight ? _anchor.X + cat / 2 - w : _anchor.X - cat / 2;
        Position = new PixelPoint(x, _anchor.Y - h);
    }

    // ═════════════ 클릭 / 드래그 ═════════════

    private PixelPoint ScreenPoint(PointerEventArgs e) => this.PointToScreen(e.GetPosition(this));

    private void OnCatPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(CatArea).Properties.IsLeftButtonPressed) return;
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

    private void OnMenuCheck(object? sender, RoutedEventArgs e) => _ = A.CheckNowAsync();
    private void OnMenuSettings(object? sender, RoutedEventArgs e) => A.ShowWindow();
    private void OnMenuQuit(object? sender, RoutedEventArgs e) =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();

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
            ButtonFor("자세히 보기", () => { CloseBubble(); A.ShowWindow(); });
        }
        else if (A.IsChecking)
        {
            Line("스토어 보고 오는 중이에요…", bold: true);
            Line("잠깐만 기다려 주세요냥", dim: true);
        }
        else
        {
            string[] calm = ["새 소식은 없어요. 냥", "다 잘 올라가 있어요!", "조용한 하루예요~", "변한 건 없어요. 제가 지켜볼게요"];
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

    private void ButtonFor(string text, Action onClick)
    {
        var b = new Button { Content = text, Classes = { "bubble" } };
        b.Click += (_, _) => { _lastTouch = DateTime.Now; onClick(); };
        BubbleButtons.Children.Add(b);
    }

    // ═════════════ 애니메이션 (100ms 마다) ═════════════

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

        if (Bubble.IsVisible && !Bubble.IsPointerOver && !CatArea.IsPointerOver &&
            DateTime.Now - _bubbleOpenedAt > BubbleTimeout)
            CloseBubble();

        var mood = CurrentMood();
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
                // 꼬리 살랑 + 가끔 눈 깜빡
                frame = _tick % 20 < 14 ? "idle_0" : "idle_1";
                if (_tick >= _nextBlink)
                {
                    frame = "blink";
                    if (_tick >= _nextBlink + 1) _nextBlink = _tick + 30 + _rng.Next(40);
                }
                break;
        }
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
