using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;

namespace StoreWatcher.Views;

/// <summary>
/// 감시할 앱 고르기: 계정에서 불러온 앱 중 알림 받을 앱만 체크.
/// 체크를 끈 앱은 목록에 남아 있지만 확인·알림·예약 대상에서 빠지고, '앱 다시 불러오기'를 해도 다시 켜지지 않음.
/// </summary>
public class AppPickerWindow : Window
{
    private sealed class Row
    {
        public required WatchTarget Target { get; init; }
        public bool Checked { get; set; }
        public CheckBox? Box { get; set; }
    }

    private readonly List<Row> _rows;
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly TextBox _search = new() { Watermark = "이름·패키지명 검색" };
    private readonly TextBlock _count = new() { FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };

    /// <param name="accountId">이 계정의 앱만 (null 이면 전체)</param>
    /// <param name="intro">맨 위 안내 문구 (예: 연결 직후)</param>
    public AppPickerWindow(string? accountId = null, string? intro = null)
    {
        var cfg = App.Instance.Config;
        var account = accountId == null ? null : cfg.Accounts.FirstOrDefault(a => a.Id == accountId);
        _rows = cfg.Targets
            .Where(t => accountId == null || t.AccountId == accountId)
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Platform)
            .Select(t => new Row { Target = t, Checked = t.Enabled })
            .ToList();

        Title = account != null ? $"감시할 앱 고르기 · {account.DisplayName}" : "감시할 앱 고르기";
        Width = 520; Height = 600; MinWidth = 400; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://StoreWatcher/Assets/app.png")));

        _search.TextChanged += (_, _) => Render();

        var all = new Button { Content = "보이는 앱 모두 체크", FontSize = 12 };
        all.Click += (_, _) => SetVisible(true);
        var none = new Button { Content = "보이는 앱 모두 해제", FontSize = 12 };
        none.Click += (_, _) => SetVisible(false);

        var save = new Button { Content = "저장", Classes = { "accent" } };
        save.Click += (_, _) => Save();
        var cancel = new Button { Content = "취소" };
        cancel.Click += (_, _) => Close();

        var header = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 8),
            Children =
            {
                new TextBlock { Text = "알림 받을 앱만 체크하세요", FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = (intro != null ? intro + "\n" : "") +
                           "체크를 끈 앱은 확인·알림·고양이 소식에서 빠져요. 목록에는 남아 있어서 언제든 다시 켤 수 있고, '앱 다시 불러오기'를 해도 다시 켜지지 않아요.",
                    FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap,
                },
                _search,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { all, none, _count } },
            },
        };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0),
            Children = { cancel, save },
        };

        var root = new DockPanel { Margin = new Thickness(18, 14) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(new Border
        {
            Classes = { "card" },
            Child = new ScrollViewer { Content = _list },
        });
        Content = root;

        Render();
    }

    private IEnumerable<Row> Visible()
    {
        var q = (_search.Text ?? "").Trim();
        return q.Length == 0
            ? _rows
            : _rows.Where(r => r.Target.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                               r.Target.AppKey.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private void Render()
    {
        _list.Children.Clear();
        var visible = Visible().ToList();
        if (visible.Count == 0)
            _list.Children.Add(new TextBlock { Text = _rows.Count == 0 ? "불러온 앱이 없어요." : "검색 결과가 없어요.", FontSize = 12, Opacity = 0.6 });

        foreach (var r in visible)
        {
            var t = r.Target;
            var label = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = t.Name, FontSize = 13 },
                    new TextBlock { Text = $"{Services.Messages.PlatformName(t.Platform)} · {t.AppKey}", FontSize = 11, Opacity = 0.6 },
                },
            };
            var cb = new CheckBox { Content = label, IsChecked = r.Checked };
            cb.IsCheckedChanged += (_, _) => { r.Checked = cb.IsChecked == true; UpdateCount(); };
            r.Box = cb;
            _list.Children.Add(cb);
        }
        UpdateCount();
    }

    private void SetVisible(bool on)
    {
        foreach (var r in Visible())
        {
            r.Checked = on;
            if (r.Box != null) r.Box.IsChecked = on;
        }
        UpdateCount();
    }

    private void UpdateCount() =>
        _count.Text = $"{_rows.Count}개 중 {_rows.Count(r => r.Checked)}개 감시";

    private void Save()
    {
        var turnedOn = false;
        foreach (var r in _rows)
        {
            if (r.Checked && !r.Target.Enabled) turnedOn = true;
            r.Target.Enabled = r.Checked;
        }
        App.Instance.SaveConfig();
        if (turnedOn) _ = App.Instance.CheckNowAsync(); // 새로 켠 앱의 기준값 저장
        Close();
    }
}
