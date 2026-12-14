using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace StoreWatcher.Services;

/// <summary>OS별 처리: 알림, 로그인 시 자동 실행, 파일/URL 열기</summary>
public static class OsIntegration
{
    private const string AppId = "com.storewatcher.app";
    public const string BackgroundArg = "--background";

    // ───────────── 알림 ─────────────

    public static void Notify(string title, string body)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                Run("osascript", "-e",
                    $"display notification \"{EscAs(body)}\" with title \"{EscAs(title)}\" sound name \"Glass\"");
            }
            else if (OperatingSystem.IsWindows())
            {
                NotifyWindows(title, body);
            }
            else
            {
                Run("notify-send", title, body);
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"알림 실패: {e.Message}");
        }
    }

    private static string EscAs(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Windows 10/11 토스트 (PowerShell WinRT, 설치 없이 동작)</summary>
    private static void NotifyWindows(string title, string body)
    {
        var lines = body.Split('\n').Take(6); // 토스트 표시 한도
        var xml = $"""
            <toast><visual><binding template="ToastGeneric">
            <text>{SecurityElement.Escape(title)}</text>
            <text>{SecurityElement.Escape(string.Join("\n", lines))}</text>
            </binding></visual><audio src="ms-winsoundevent:Notification.Default"/></toast>
            """;
        var script = $$"""
            [Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
            [Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null
            $x = New-Object Windows.Data.Xml.Dom.XmlDocument
            $x.LoadXml([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(xml))}}')))
            $t = [Windows.UI.Notifications.ToastNotification]::new($x)
            [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe').Show($t)
            """;
        Run("powershell.exe", "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden",
            "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
    }

    // ───────────── 열기 ─────────────

    public static void Open(string target)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) Run("open", target);
            else Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"열기 실패: {e.Message}");
        }
    }

    // ───────────── 로그인 시 자동 실행 ─────────────

    private static string ExePath =>
        Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 경로를 찾지 못했어요.");

    private static string MacAgentPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", AppId + ".plist");

    private static string LinuxAutostartPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "autostart", "storewatcher.desktop");

    private const string WinRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsLaunchAtLoginEnabled
    {
        get
        {
            if (OperatingSystem.IsMacOS()) return File.Exists(MacAgentPath);
            if (OperatingSystem.IsWindows()) return WinGetRun() != null;
            return File.Exists(LinuxAutostartPath);
        }
    }

    /// <summary>Mac: 실행 파일이 .app 안에 있으면 그 .app 경로 (없으면 null)</summary>
    public static string? AppBundleOf(string exe)
    {
        var i = exe.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal);
        return i < 0 ? null : exe[..(i + 4)];
    }

    /// <summary>Mac LaunchAgent 내용. .app 이면 더블클릭과 같은 방식(open)으로 띄움</summary>
    public static string MacAgentXml(string exe)
    {
        var bundle = AppBundleOf(exe);
        var args = bundle != null
            ? new[] { "/usr/bin/open", "-g", bundle, "--args", BackgroundArg }   // -g: 앞으로 가져오지 않음
            : new[] { exe, BackgroundArg };
        var items = string.Join("\n", args.Select(a => $"        <string>{SecurityElement.Escape(a)}</string>"));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key><string>{AppId}</string>
                <key>ProgramArguments</key>
                <array>
            {items}
                </array>
                <key>RunAtLoad</key><true/>
                <key>ProcessType</key><string>Interactive</string>
            </dict>
            </plist>
            """;
    }

    /// <summary>등록된 자동 실행이 가리키는 앱 경로 (.app 또는 실행 파일). 못 찾으면 null</summary>
    public static string? RegisteredTarget(string registration)
    {
        var quoted = System.Text.RegularExpressions.Regex.Match(registration, "^\"([^\"]+)\"");   // Windows: "경로" --background
        if (quoted.Success) return quoted.Groups[1].Value;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(registration, "<string>(/[^<]+)</string>"))
        {
            var v = m.Groups[1].Value.Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&apos;", "'");
            if (v != "/usr/bin/open") return v;
        }
        return null;
    }

    public static void SetLaunchAtLogin(bool enable)
    {
        if (OperatingSystem.IsMacOS())
        {
            if (!enable) { if (File.Exists(MacAgentPath)) File.Delete(MacAgentPath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(MacAgentPath)!);
            File.WriteAllText(MacAgentPath, MacAgentXml(ExePath));
        }
        else if (OperatingSystem.IsWindows())
        {
            WinSetRun(enable ? $"\"{ExePath}\" {BackgroundArg}" : null);
        }
        else
        {
            if (!enable) { if (File.Exists(LinuxAutostartPath)) File.Delete(LinuxAutostartPath); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(LinuxAutostartPath)!);
            File.WriteAllText(LinuxAutostartPath,
                $"[Desktop Entry]\nType=Application\nName=StoreWatcher\nExec=\"{ExePath}\" {BackgroundArg}\nX-GNOME-Autostart-enabled=true\n");
        }
    }

    /// <summary>
    /// 켜져 있는데 등록된 앱이 없어졌으면(폴더를 옮김 등) 지금 실행 중인 앱으로 다시 등록.
    /// 등록된 앱이 그대로 있으면 건드리지 않음 (개발용 빌드를 띄워도 바뀌지 않게)
    /// </summary>
    public static void RepairLaunchAtLogin()
    {
        try
        {
            string? reg = null;
            if (OperatingSystem.IsMacOS() && File.Exists(MacAgentPath)) reg = File.ReadAllText(MacAgentPath);
            else if (OperatingSystem.IsWindows()) reg = WinGetRun();
            if (reg == null) return;
            var target = RegisteredTarget(reg);
            if (target != null && (File.Exists(target) || Directory.Exists(target))) return;
            SetLaunchAtLogin(true);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"자동 실행 등록 확인 실패: {e.Message}");
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? WinGetRun()
    {
        using var key = Registry.CurrentUser.OpenSubKey(WinRunKey);
        return key?.GetValue("StoreWatcher") as string;
    }

    [SupportedOSPlatform("windows")]
    private static void WinSetRun(string? command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(WinRunKey);
        if (command == null) key.DeleteValue("StoreWatcher", false);
        else key.SetValue("StoreWatcher", command);
    }

    // ───────────── 공통 ─────────────

    private static void Run(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi);
    }
}
