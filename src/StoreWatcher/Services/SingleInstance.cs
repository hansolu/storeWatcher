using System.Diagnostics;

namespace StoreWatcher.Services;

/// <summary>
/// 한 번에 하나만 실행.
/// - 설정 폴더의 .lock 파일을 잡은 프로세스가 '실행 중인 StoreWatcher'
/// - 두 번째로 실행하면 .show 파일을 만들어 기존 프로세스에게 창을 띄우라고 알림
/// - 기존 프로세스가 응답하지 않으면(예전 버전이거나 멈춤) 사용자에게 끄고 새로 실행할지 물음
/// </summary>
public static class SingleInstance
{
    private static string LockPath => Path.Combine(Storage.Dir, ".lock");
    private static string ShowPath => Path.Combine(Storage.Dir, ".show");

    public static FileStream? TryLock()
    {
        try
        {
            Directory.CreateDirectory(Storage.Dir);
            return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>이미 실행 중인 StoreWatcher에게 창을 띄우라고 요청. 제한 시간 안에 응답하면 true</summary>
    public static bool RequestShowExisting(TimeSpan timeout)
    {
        try
        {
            File.WriteAllText(ShowPath, Environment.ProcessId.ToString());
            var until = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < until)
            {
                if (!File.Exists(ShowPath)) return true; // 기존 프로세스가 받아서 지움
                Thread.Sleep(100);
            }
            File.Delete(ShowPath); // 아무도 안 받음 → 예전 버전이거나 응답 없음
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>다른 실행에서 온 '창 띄우기' 요청을 감시. 반환값을 들고 있어야 계속 감시함</summary>
    public static IDisposable WatchShowRequests(Action onShow)
    {
        Directory.CreateDirectory(Storage.Dir);
        TryDelete(ShowPath); // 지난 실행이 남긴 요청 정리

        void Handle()
        {
            if (!File.Exists(ShowPath)) return;
            TryDelete(ShowPath);
            onShow();
        }

        var watcher = new FileSystemWatcher(Storage.Dir, ".show")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            EnableRaisingEvents = true,
        };
        watcher.Created += (_, _) => Handle();
        watcher.Changed += (_, _) => Handle();

        // 파일 감시가 놓치는 경우를 대비해 1초마다 한 번 더 확인
        var timer = new Timer(_ => Handle(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        return new Both(watcher, timer);
    }

    /// <summary>나를 뺀 다른 StoreWatcher 프로세스</summary>
    public static List<Process> OtherProcesses()
    {
        var me = Environment.ProcessId;
        return Process.GetProcessesByName("StoreWatcher").Where(p => p.Id != me).ToList();
    }

    /// <summary>다른 StoreWatcher를 끄고 잠금을 넘겨받음. 실패하면 null</summary>
    public static FileStream? KillOthersAndLock(TimeSpan timeout)
    {
        foreach (var p in OtherProcesses())
        {
            try { p.Kill(); } catch { /* 이미 끝났거나 권한 없음 */ }
        }
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (TryLock() is { } l) return l;
            Thread.Sleep(200);
        }
        return null;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* 무시 */ }
    }

    private sealed class Both(IDisposable a, IDisposable b) : IDisposable
    {
        public void Dispose() { a.Dispose(); b.Dispose(); }
    }
}
