using System.Collections.Concurrent;

namespace StoreWatcher.Services;

public sealed record TargetResult(WatchTarget Target, string SnapshotKey, string? Track, Snapshot? Snapshot, string? Error);

public sealed record CheckReport(List<TargetResult> Results, List<StoreEvent> Events)
{
    public int ErrorCount => Results.Count(r => r.Error != null);
}

/// <summary>전체 확인 흐름: 조회 → 비교 → 예약 메모/양식 첨부 → 상태 저장</summary>
public static class Watcher
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly ConcurrentDictionary<string, object> Clients = new();

    public const string TestFlightTrack = "testflight";

    public static string SnapshotKey(WatchTarget t, string? track) =>
        track == null ? t.Key : $"{t.Key}#{track}";

    /// <summary>
    /// 대상별로 확인할 트랙. null = 기본(App Store 스토어 버전 / 공개 스토어).
    /// Google Play 계정은 설정한 트랙들, App Store 계정은 기본 + (켜져 있으면) TestFlight.
    /// </summary>
    public static List<string?> TracksFor(WatchTarget t, Account? account)
    {
        if (account?.Platform == Platform.GooglePlay)
            return account.Tracks.DefaultIfEmpty("production").Select(x => (string?)x).ToList();
        if (account?.Platform == Platform.AppStore && account.WatchTestFlight && t.AppleAppId != null)
            return new() { null, TestFlightTrack };
        return new() { null };
    }

    // ───────────── 계정 ─────────────

    public static GooglePlayApi GoogleClient(Account a)
    {
        var secret = SecretStore.Get(a.Id) ?? throw new InvalidOperationException($"'{a.DisplayName}' 계정 키를 찾지 못했어요. 계정을 다시 추가해 주세요.");
        return (GooglePlayApi)Clients.GetOrAdd(a.Id + secret.GetHashCode(), _ => new GooglePlayApi(secret));
    }

    public static AppStoreConnectApi AppleClient(Account a)
    {
        var secret = SecretStore.Get(a.Id) ?? throw new InvalidOperationException($"'{a.DisplayName}' 계정 키를 찾지 못했어요. 계정을 다시 추가해 주세요.");
        return (AppStoreConnectApi)Clients.GetOrAdd(a.Id + secret.GetHashCode(), _ => new AppStoreConnectApi(a.IssuerId!, a.KeyId!, secret));
    }

    /// <summary>계정의 앱 목록을 불러와 감시 대상에 추가. 추가된 개수 반환.</summary>
    public static async Task<int> SyncAccountAsync(AppConfig cfg, Account a, CancellationToken ct = default)
    {
        var added = 0;
        if (a.Platform == Platform.GooglePlay)
        {
            foreach (var (pkg, name) in await GoogleClient(a).ListAppsAsync(ct))
            {
                var existing = cfg.Targets.FirstOrDefault(t => t.Platform == Platform.GooglePlay && t.AppKey == pkg);
                if (existing != null) { existing.AccountId ??= a.Id; continue; }
                cfg.Targets.Add(new WatchTarget { Platform = Platform.GooglePlay, AppKey = pkg, Name = name, AccountId = a.Id });
                added++;
            }
        }
        else
        {
            foreach (var (appId, bundle, name) in await AppleClient(a).ListAppsAsync(ct))
            {
                var existing = cfg.Targets.FirstOrDefault(t => t.Platform == Platform.AppStore && t.AppKey == bundle);
                if (existing != null) { existing.AccountId ??= a.Id; existing.AppleAppId ??= appId; continue; }
                cfg.Targets.Add(new WatchTarget { Platform = Platform.AppStore, AppKey = bundle, Name = name, AccountId = a.Id, AppleAppId = appId });
                added++;
            }
        }
        return added;
    }

    // ───────────── 확인 ─────────────

    public static async Task<CheckReport> CheckAllAsync(AppConfig cfg, AppState state, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var jobs = new List<Task<(TargetResult Result, List<StoreEvent> Events)>>();
            foreach (var t in cfg.Targets.Where(t => t.Enabled))
            {
                var account = t.AccountId == null ? null : cfg.Accounts.FirstOrDefault(a => a.Id == t.AccountId);
                foreach (var track in TracksFor(t, account))
                    jobs.Add(CheckOneAsync(cfg, state, t, account, track, ct));
            }

            var done = await Task.WhenAll(jobs);
            var events = new List<StoreEvent>();
            foreach (var (result, evs) in done)
            {
                if (result.Error == null && result.Snapshot != null)
                    state.Snapshots[result.SnapshotKey] = result.Snapshot;
                events.AddRange(evs);
            }

            ApplyReservations(cfg, events);

            state.History.InsertRange(0, events);
            if (state.History.Count > 300) state.History.RemoveRange(300, state.History.Count - 300);
            state.LastCheckedLocal = DateTime.Now;

            Storage.Save(state);
            if (events.Count > 0) Storage.Save(cfg); // 예약 상태 변경 저장

            return new CheckReport(done.Select(d => d.Result).ToList(), events);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<(TargetResult, List<StoreEvent>)> CheckOneAsync(
        AppConfig cfg, AppState state, WatchTarget t, Account? account, string? track, CancellationToken ct)
    {
        var key = SnapshotKey(t, track);
        state.Snapshots.TryGetValue(key, out var prev);
        try
        {
            Snapshot cur;
            if (account?.Platform == Platform.GooglePlay)
            {
                cur = await GoogleClient(account).GetTrackAsync(t.AppKey, track!, ct);
                cur.Url = $"https://play.google.com/store/apps/details?id={t.AppKey}";
            }
            else if (account?.Platform == Platform.AppStore && t.AppleAppId != null && track == TestFlightTrack)
            {
                cur = await AppleClient(account).GetTestFlightAsync(t.AppleAppId, ct: ct);
                cur.Url = $"https://appstoreconnect.apple.com/apps/{t.AppleAppId}/testflight";
            }
            else if (account?.Platform == Platform.AppStore && t.AppleAppId != null)
            {
                cur = await AppleClient(account).GetVersionsAsync(t.AppleAppId, ct: ct);
                cur.Url = $"https://apps.apple.com/app/id{t.AppleAppId}";
            }
            else
            {
                cur = await PublicStores.FetchAsync(t.Platform, t.AppKey, cfg.Lang, cfg.Country, ct);
            }
            cur.Title ??= t.Name;

            var events = ChangeDetector.Compare(t, prev, cur, track, cfg.NotifyReviewChanges);
            foreach (var e in events) await FillDateAsync(cfg, t, account, track, cur, e, ct);

            return (new TargetResult(t, key, track, cur, null), events);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return (new TargetResult(t, key, track, prev, e.Message), new List<StoreEvent>());
        }
    }

    /// <summary>
    /// 기본은 감지 시각. 공개 스토어의 업데이트 시각이 감지 시각과 N시간(기본 12) 이내로 차이 나면 그 시각을 사용.
    /// (공개 정보가 아직 이전 버전을 가리키면 시각 차이가 커서 자연스럽게 걸러짐)
    /// </summary>
    private static async Task FillDateAsync(AppConfig cfg, WatchTarget t, Account? account, string? track, Snapshot cur, StoreEvent e, CancellationToken ct)
    {
        e.Date = e.DetectedAt;
        if (e.Kind == EventKind.TestBuild)
        {
            // TestFlight 는 빌드 업로드 시각을 날짜로 (감지 시각과 가까울 때)
            if (ChooseStoreDate(e.DetectedAt, cur.StoreDate, cfg.StoreDateToleranceHours) is { } up)
            {
                e.Date = up;
                e.DateFromStore = true;
            }
            return;
        }
        if (!e.IsPublished) return;

        long? storeDate = null;
        if (account == null)
        {
            storeDate = cur.StoreDate;
        }
        else if (track is null or "production")
        {
            // 계정 API엔 공개 시각이 없어서 공개 스토어 정보로 보완 (테스트 트랙은 공개 정보 없음)
            try
            {
                var pub = await PublicStores.FetchAsync(t.Platform, t.AppKey, cfg.Lang, cfg.Country, ct);
                if (pub.Found) storeDate = pub.StoreDate;
            }
            catch { /* 비공개 앱 등은 무시 */ }
        }

        if (ChooseStoreDate(e.DetectedAt, storeDate, cfg.StoreDateToleranceHours) is { } d)
        {
            e.Date = d;
            e.DateFromStore = true;
        }
    }

    /// <summary>스토어 시각이 감지 시각과 toleranceHours 이내면 스토어 시각(로컬), 아니면 null</summary>
    public static DateTime? ChooseStoreDate(DateTime detectedLocal, long? storeUnix, double toleranceHours)
    {
        if (storeUnix is not { } sd) return null;
        var store = DateTimeOffset.FromUnixTimeSeconds(sd).LocalDateTime;
        return Math.Abs((detectedLocal - store).TotalHours) <= toleranceHours ? store : null;
    }

    // ───────────── 메시지 예약 ─────────────

    private static string Norm(string? v) => (v ?? "").Trim().TrimStart('v', 'V');

    public static void ApplyReservations(AppConfig cfg, List<StoreEvent> events)
    {
        foreach (var e in events)
        {
            var key = $"{e.Platform}:{e.AppKey}";
            foreach (var r in cfg.Reservations.Where(r => r.TargetKeys.Contains(key) && !r.FiredKeys.Contains(key)).ToList())
            {
                if (r.Trigger == ReservationTrigger.Published && !e.IsPublished) continue;
                if (!string.IsNullOrWhiteSpace(r.ExpectedVersion) && Norm(r.ExpectedVersion) != Norm(e.Version)) continue;

                // 공통 메모 + 스토어별 메모
                var memo = string.Join("\n", new[] { r.Memo.Trim(), r.PlatformMemo(e.Platform) }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
                e.Memo = string.IsNullOrEmpty(e.Memo) ? memo : $"{e.Memo}\n{memo}";

                r.FiredAt = DateTime.Now;
                r.FiredLog.Add($"{DateTime.Now:MM/dd HH:mm} {e.AppName} {Messages.OsName(e.Platform)}{Messages.TrackSuffix(e.Track)} {Messages.KindName(e)} {e.Version}" +
                               (e.Build != null ? $" ({e.Build})" : ""));

                // '모든 변경' 예약은 심사 단계마다 메모만 붙이고, 공개됐을 때 결과 기록
                if (!e.IsPublished) continue;
                r.FiredKeys.Add(key);
                r.Hits.Add(new ReservationHit
                {
                    TargetKey = key, AppName = e.AppName, Platform = e.Platform,
                    Version = e.Version, Build = e.Build, Date = e.Date,
                });

                if (r.Done)
                {
                    r.Reports = r.TemplateIds
                        .Select(id => cfg.Templates.FirstOrDefault(t => t.Id == id))
                        .Where(t => t != null)
                        .Select(t => new FilledReport { TemplateName = t!.Name, Text = Messages.Fill(t, r) })
                        .ToList();
                    e.Reports.AddRange(r.Reports);
                }
                else
                {
                    var waiting = r.TargetKeys.Where(k => !r.FiredKeys.Contains(k)).Select(k => DescribeKey(cfg, k));
                    e.WaitingFor = string.Join(", ", waiting);
                }
            }
        }
    }

    private static string DescribeKey(AppConfig cfg, string key)
    {
        var t = cfg.Targets.FirstOrDefault(x => x.Key == key);
        if (t != null) return $"{t.Name} {Messages.OsName(t.Platform)}";
        return key;
    }
}
