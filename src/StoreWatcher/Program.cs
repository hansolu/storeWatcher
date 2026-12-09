using Avalonia;
using StoreWatcher.Services;

namespace StoreWatcher;

internal static class Program
{
    public static bool StartedInBackground { get; private set; }
    /// <summary>개발용: 고양이에게 예시 소식을 넣어 말풍선 확인 (--cat-demo)</summary>
    public static bool CatDemo { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // 창 없이 1회 확인 (테스트·스크립트용)
        if (args.Contains("--check-once"))
            return Cli.RunOnceAsync().GetAwaiter().GetResult();

        // 중복 실행 방지
        using var instanceLock = TryLock();
        if (instanceLock == null)
        {
            Console.Error.WriteLine("StoreWatcher가 이미 실행 중이에요.");
            return 0;
        }

        StartedInBackground = args.Contains(OsIntegration.BackgroundArg);
        CatDemo = args.Contains("--cat-demo");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    private static FileStream? TryLock()
    {
        try
        {
            Directory.CreateDirectory(Storage.Dir);
            return new FileStream(Path.Combine(Storage.Dir, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new MacOSPlatformOptions { ShowInDock = false }) // 메뉴바 전용
            .LogToTrace();
}
