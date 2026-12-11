using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using StoreWatcher.Services;

namespace StoreWatcher.Views;

/// <summary>
/// 다른 StoreWatcher가 실행 중인데 응답하지 않을 때(예전 버전이거나 멈춤) 보여주는 창.
/// 예전 것을 끄고 이 버전으로 실행할 수 있게 함.
/// </summary>
public class AlreadyRunningWindow : Window
{
    private readonly TextBlock _msg = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
    private readonly Button _replace = new() { Content = "예전 것 끄고 새로 실행", Classes = { "accent" } };
    private bool _handedOver;

    public AlreadyRunningWindow()
    {
        Title = "StoreWatcher";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://StoreWatcher/Assets/app.png")));

        var count = SingleInstance.OtherProcesses().Count;
        var quit = new Button { Content = "그냥 닫기" };
        quit.Click += (_, _) => Close();
        _replace.Click += async (_, _) => await ReplaceAsync();

        Content = new StackPanel
        {
            Margin = new Thickness(20, 18),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "StoreWatcher가 이미 실행 중이에요", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = "실행 중인 StoreWatcher가 응답하지 않아요. 예전 버전이 메뉴바(Windows는 트레이)에 남아 있을 때 주로 생겨요.\n" +
                           "'예전 것 끄고 새로 실행'을 누르면 그쪽을 끄고 지금 버전으로 시작해요. 설정과 계정은 그대로예요." +
                           (count > 1 ? $"\n(실행 중인 StoreWatcher {count}개를 모두 꺼요)" : ""),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                },
                _msg,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 6, 0, 0),
                    Children = { quit, _replace },
                },
            },
        };

        // 넘겨받지 않고 닫으면 이 프로세스도 끝냄 (창 없이 남지 않게)
        Closed += (_, _) => { if (!_handedOver) App.Instance.Quit(); };
    }

    private async Task ReplaceAsync()
    {
        _replace.IsEnabled = false;
        _replace.Content = "끄는 중…";
        var lockFile = await Task.Run(() => SingleInstance.KillOthersAndLock(TimeSpan.FromSeconds(5)));
        if (lockFile == null)
        {
            _msg.Text = "예전 StoreWatcher를 끄지 못했어요. 메뉴바 아이콘 → 종료로 끄거나, 활성 상태 보기(Windows는 작업 관리자)에서 StoreWatcher를 종료한 뒤 다시 실행하세요.";
            _msg.IsVisible = true;
            _replace.Content = "다시 시도";
            _replace.IsEnabled = true;
            return;
        }

        Program.InstanceLock = lockFile;
        _handedOver = true;
        Close();
        App.Instance.Start();
    }
}
