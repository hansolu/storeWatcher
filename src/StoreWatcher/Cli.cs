using StoreWatcher.Services;

namespace StoreWatcher;

/// <summary>`StoreWatcher --check-once` : 창 없이 1회 확인하고 결과 출력</summary>
internal static class Cli
{
    public static async Task<int> RunOnceAsync()
    {
        var cfg = Storage.LoadConfig();
        var state = Storage.LoadState();
        Console.WriteLine($"설정: {Storage.ConfigPath} (계정 {cfg.Accounts.Count}개, 앱 {cfg.Targets.Count}개)");

        var report = await Watcher.CheckAllAsync(cfg, state);
        foreach (var r in report.Results)
        {
            var s = r.Snapshot;
            var line = $"[{Messages.PlatformName(r.Target.Platform)}{(r.Track != null ? "/" + r.Track : "")}] {r.Target.Name} ({r.Target.AppKey})";
            if (r.Error != null) line += $" → 오류: {r.Error}";
            else
            {
                line += $" → 공개: {Rel(s?.Live)}";
                if (s?.Pending != null) line += $" / 진행: {Rel(s.Pending)}";
                if (s is { Found: false }) line += " (스토어에 없음)";
            }
            Console.WriteLine(line);
        }

        foreach (var e in report.Events)
        {
            Console.WriteLine($"\n=== {Messages.Title(e)}\n{Messages.Body(e)}");
            foreach (var r in e.Reports) Console.WriteLine($"--- {r.TemplateName}\n{r.Text}");
            OsIntegration.Notify(Messages.Title(e), Messages.Body(e));
            if (!string.IsNullOrWhiteSpace(cfg.SlackWebhookUrl))
                try { await Messages.SendSlackAsync(cfg.SlackWebhookUrl, e); } catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        }
        return report.ErrorCount > 0 ? 1 : 0;
    }

    private static string Rel(ReleaseInfo? r) =>
        r == null ? "-" : $"v{r.Version ?? "?"}" + (r.Build != null ? $" ({r.Build})" : "") + $" [{Messages.StateName(r.State)}]";
}
