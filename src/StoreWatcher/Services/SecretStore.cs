using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace StoreWatcher.Services;

/// <summary>
/// 계정 키 보관.
/// - macOS: 키체인 (security CLI)
/// - Windows: DPAPI(현재 사용자) 로 암호화한 파일
/// - 기타: 권한 600 파일
/// </summary>
public static class SecretStore
{
    private const string Service = "StoreWatcher";
    private static string Dir => Path.Combine(Storage.Dir, "secrets");

    public static void Set(string id, string secret)
    {
        if (OperatingSystem.IsMacOS())
        {
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
            RunSecurity(out _, "add-generic-password", "-U", "-s", Service, "-a", id, "-w", b64);
        }
        else if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(PathFor(id), ProtectWin(Encoding.UTF8.GetBytes(secret)));
        }
        else
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(PathFor(id), secret);
            File.SetUnixFileMode(PathFor(id), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    public static string? Get(string id)
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                return RunSecurity(out var output, "find-generic-password", "-s", Service, "-a", id, "-w")
                    ? Encoding.UTF8.GetString(Convert.FromBase64String(output.Trim()))
                    : null;
            }
            if (!File.Exists(PathFor(id))) return null;
            if (OperatingSystem.IsWindows())
                return Encoding.UTF8.GetString(UnprotectWin(File.ReadAllBytes(PathFor(id))));
            return File.ReadAllText(PathFor(id));
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"키 읽기 실패({id}): {e.Message}");
            return null;
        }
    }

    public static void Delete(string id)
    {
        if (OperatingSystem.IsMacOS())
            RunSecurity(out _, "delete-generic-password", "-s", Service, "-a", id);
        else if (File.Exists(PathFor(id)))
            File.Delete(PathFor(id));
    }

    private static string PathFor(string id) => Path.Combine(Dir, id + ".key");

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWin(byte[] data) => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWin(byte[] data) => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);

    private static bool RunSecurity(out string stdout, params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/security")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        stdout = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0;
    }
}
