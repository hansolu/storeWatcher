using Avalonia;
using StoreWatcher.Services;

namespace StoreWatcher;

internal static class Program
{
    public static bool StartedInBackground { get; private set; }
    /// <summary>개발용: 고양이에게 예시 소식을 넣어 말풍선 확인 (--cat-demo)</summary>
    public static bool CatDemo { get; private set; }
    /// <summary>실행 중 표시 잠금. 프로세스가 끝날 때까지 들고 있음 (null 이면 다른 StoreWatcher가 실행 중)</summary>
    public static FileStream? InstanceLock { get; set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // 창 없이 1회 확인 (테스트·스크립트용)
        if (args.Contains("--check-once"))
            return Cli.RunOnceAsync().GetAwaiter().GetResult();

        StartedInBackground = args.Contains(OsIntegration.BackgroundArg);

        // 중복 실행 방지: 이미 실행 중이면 그쪽 창을 띄우고 끝냄.
        // 응답이 없으면(예전 버전이거나 멈춤) 앱을 띄워 사용자에게 물어봄 (AlreadyRunningWindow)
        InstanceLock = SingleInstance.TryLock();
        if (InstanceLock == null)
        {
            if (StartedInBackground) return 0; // 로그인 자동 실행이면 조용히 끝냄
            if (SingleInstance.RequestShowExisting(TimeSpan.FromSeconds(3)))
            {
                Console.Error.WriteLine("이미 실행 중인 StoreWatcher 창을 띄웠어요.");
                return 0;
            }
        }

        CatDemo = args.Contains("--cat-demo");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new MacOSPlatformOptions { ShowInDock = false }) // 메뉴바 전용
            .LogToTrace();
}
