using System.Text.RegularExpressions;
using System.Collections.Concurrent;

namespace StoreWatcher.Services;

public sealed record TargetResult(WatchTarget Target, string SnapshotKey, string? Track, Snapshot? Snapshot, string? Error)
{
    /// <summary>조회가 막혀서 대신 읽은 공개 스토어 정보 (없으면 null)</summary>
    public Snapshot? Public { get; init; }
}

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
            // 지난번 한도 초과 대기를 이어서 (앱을 다시 켜도 한도를 더 쓰지 않게)
            var google = cfg.Accounts.Where(a => a.Platform == Platform.GooglePlay).ToList();
            foreach (var a in google)
                if (state.QuotaUntil.TryGetValue(a.Id, out var until))
                    try { var c = GoogleClient(a); if (until > c.QuotaUntil) c.QuotaUntil = until; } catch { /* 키 없음 등은 조회 때 오류로 보임 */ }

            // 공개(production·App Store) 줄을 먼저 보내서, 한도에 걸려도 중요한 쪽이 먼저 확인되게
            var work = new List<(WatchTarget T, Account? A, string? Track)>();
            foreach (var t in cfg.Targets.Where(t => t.Enabled))
            {
                var account = t.AccountId == null ? null : cfg.Accounts.FirstOrDefault(a => a.Id == t.AccountId);
                foreach (var track in TracksFor(t, account)) work.Add((t, account, track));
            }
            var jobs = OrderForCheck(work).Select(w => CheckOneAsync(cfg, state, w.T, w.A, w.Track, ct)).ToList();

            var done = await Task.WhenAll(jobs);
            var events = new List<StoreEvent>();
            foreach (var (result, evs) in done)
            {
                if (result.Error == null && result.Snapshot != null)
                {
                    state.Snapshots[result.SnapshotKey] = result.Snapshot;
                    state.PublicInfo.Remove(result.SnapshotKey); // 제대로 확인됐으니 대신 값은 필요 없음
                }
                if (result.Public is { } pub)
                {
                    state.PublicInfo[result.SnapshotKey] = pub;
                    // 마지막 확인 값과 같은 버전이면 공개 날짜를 그대로 채워 둠
                    if (state.Snapshots.TryGetValue(result.SnapshotKey, out var last) && last.Live != null
                        && pub.StoreDate != null && PublicDateMatches(pub.Live?.Version, last.Live.Version))
                    {
                        last.StoreDate = pub.StoreDate;
                        last.StoreDateVersion = pub.Live?.Version ?? "?";
                    }
                }
                events.AddRange(evs);
            }
            foreach (var a in google)
                try
                {
                    var until = GoogleClient(a).QuotaUntil;
                    if (until > DateTime.UtcNow) state.QuotaUntil[a.Id] = until; else state.QuotaUntil.Remove(a.Id);
                }
                catch { }

            ApplyReservations(cfg, events);

            state.History.InsertRange(0, events);
            if (state.History.Count > 300) state.History.RemoveRange(300, state.History.Count - 300);
            state.LastCheckedLocal = DateTime.Now;

            Storage.Save(state);
            if (events.Count > 0) Storage.Save(cfg); // 예약 상태 변경 저장

            return new CheckReport(done.Select(d => d.Item1).ToList(), events);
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
            if (account != null && track is null or "production" && cur.Found && cur.Live != null)
                await FillPublicDateAsync(cfg, t, prev, cur, ct);

            var events = ChangeDetector.Compare(t, prev, cur, track, cfg.NotifyReviewChanges);
            foreach (var e in events) await FillDateAsync(cfg, t, account, track, cur, e, ct);

            return (new TargetResult(t, key, track, cur, null), events);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Google 공개 트랙이 막히면(한도 초과 등) Play 공개 페이지 값을 대신 읽어 둠 (표시용)
            Snapshot? pub = null;
            if (account?.Platform == Platform.GooglePlay && track is null or "production")
            {
                try
                {
                    var p = await PublicStores.FetchAsync(t.Platform, t.AppKey, cfg.Lang, cfg.Country, ct);
                    if (p.Found) pub = p;
                }
                catch (Exception pe) when (pe is not OperationCanceledException) { /* 공개 페이지도 안 되면 그냥 오류만 */ }
            }
            return (new TargetResult(t, key, track, prev, e.Message) { Public = pub }, new List<StoreEvent>());
        }
    }

    /// <summary>버전 비교 (1.0.10 &lt; 1.0.11). 숫자를 못 읽으면 null</summary>
    public static int? CompareVersions(string? a, string? b)
    {
        static int[]? Parse(string? v) =>
            v == null || !v.Any(char.IsDigit) ? null
            : System.Text.RegularExpressions.Regex.Matches(v, "\\d+").Select(m => int.TryParse(m.Value, out var n) ? n : int.MaxValue).ToArray();
        var x = Parse(a); var y = Parse(b);
        if (x == null || y == null) return null;
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0) return c;
        }
        return 0;
    }

    /// <summary>
    /// 대신 읽은 공개 페이지 정보를 쓸지: 기록된 버전보다 오래된 공개 페이지(아직 반영 전)는 안 씀.
    /// 버전을 비교할 수 없으면 씀
    /// </summary>
    public static bool PublicIsUsable(string? publicVersion, string? recordedVersion) =>
        CompareVersions(publicVersion, recordedVersion) is not < 0;

    /// <summary>확인 순서: 공개 줄(App Store 스토어 버전, Play production, 공개 스토어) 먼저, 테스트 트랙은 뒤로</summary>
    public static List<(WatchTarget T, Account? A, string? Track)> OrderForCheck(IEnumerable<(WatchTarget T, Account? A, string? Track)> work) =>
        work.OrderBy(w => w.Track is null or "production" ? 0 : 1).ToList();

    /// <summary>앱을 켤 때 바로 확인할지: 방금(15분 이내) 확인했으면 건너뜀 (다시 켤 때마다 한도를 쓰지 않게)</summary>
    public static bool ShouldCheckOnLaunch(DateTime? lastCheckedLocal, DateTime now) =>
        lastCheckedLocal is not { } last || now - last >= TimeSpan.FromMinutes(15) || last > now;

    /// <summary>
    /// 개발자 계정 API 에는 공개 날짜가 없어서, 공개 스토어 페이지의 '최근 업데이트' 날짜로 채움.
    /// 이미 지금 버전의 날짜를 가져왔으면 다시 조회하지 않음
    /// </summary>
    private static async Task FillPublicDateAsync(AppConfig cfg, WatchTarget t, Snapshot? prev, Snapshot cur, CancellationToken ct)
    {
        var version = cur.Live!.Version;
        if (prev?.StoreDate != null && prev.StoreDateVersion != null)
        {
            cur.StoreDate = prev.StoreDate;
            cur.StoreDateVersion = prev.StoreDateVersion;
            if (PublicDateMatches(prev.StoreDateVersion, version)) return;
        }
        try
        {
            var pub = await PublicStores.FetchAsync(t.Platform, t.AppKey, cfg.Lang, cfg.Country, ct);
            if (pub.Found && pub.StoreDate != null)
            {
                cur.StoreDate = pub.StoreDate;
                cur.StoreDateVersion = pub.Live?.Version ?? "?";
            }
        }
        catch { /* 비공개 앱·조회 실패는 무시 (이전 값 유지) */ }
    }

    /// <summary>
    /// 공개 페이지 버전이 지금 버전과 같으면 그 날짜는 최신.
    /// Play 는 '기기에 따라 다름'처럼 숫자 없는 버전도 있어서 그때도 맞는 것으로 봄
    /// </summary>
    public static bool PublicDateMatches(string? publicVersion, string? version) =>
        publicVersion == version || publicVersion == null || !publicVersion.Any(char.IsDigit);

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

    /// <summary>
    /// 예약에 적은 버전과 맞는지. "1.2.3", "v1.2.3", "1.2.3(45)" 모두 가능.
    /// 빌드까지 적었으면 빌드도 비교하되, 스토어가 빌드를 알려주지 않으면 버전만 본다.
    /// </summary>
    public static bool MatchesVersion(string? expected, string? version, string? build)
    {
        if (string.IsNullOrWhiteSpace(expected)) return true;
        var m = Regex.Match(expected.Trim(), @"^(.*?)\s*\(\s*([^()]+?)\s*\)$");
        if (!m.Success) return Norm(expected) == Norm(version);
        return Norm(m.Groups[1].Value) == Norm(version)
               && (string.IsNullOrWhiteSpace(build) || m.Groups[2].Value == build.Trim());
    }

    public static void ApplyReservations(AppConfig cfg, List<StoreEvent> events)
    {
        foreach (var e in events)
        {
            var key = $"{e.Platform}:{e.AppKey}";
            foreach (var r in cfg.Reservations.Where(r => r.TargetKeys.Contains(key) && !r.FiredKeys.Contains(key)).ToList())
            {
                // 새 버전·빌드(내부 테스트·TestFlight·정식)는 언제나, 심사 상태 변경은 '모든 변경' 예약만
                var newBuild = e.IsPublished || e.Kind == EventKind.TestBuild;
                if (r.Trigger == ReservationTrigger.Published && !newBuild) continue;
                if (!MatchesVersion(r.ExpectedVersion, e.Version, e.Build)) continue;

                // 공통 메모 + 스토어별 메모
                var memo = string.Join("\n", new[] { r.Memo.Trim(), r.PlatformMemo(e.Platform) }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
                if (memo.Length > 0) e.Memo = string.IsNullOrEmpty(e.Memo) ? memo : $"{e.Memo}\n{memo}";

                r.FiredAt = DateTime.Now;
                r.FiredLog.Add($"{DateTime.Now:MM/dd HH:mm} {e.AppName} {Messages.OsName(e.Platform)}{Messages.TrackSuffix(e.Track)} {Messages.KindName(e)} {e.Version}" +
                               (e.Build != null ? $" ({e.Build})" : ""));

                // 내부 테스트·TestFlight·심사 단계에는 메모만 붙이고 예약은 그대로 둔다.
                // 정식 출시(스토어 공개)됐을 때 결과를 기록하고 그 대상은 끝.
                if (!IsStoreRelease(e)) continue;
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

    /// <summary>스토어에 정식으로 공개된 변경인지 (내부·비공개·오픈 테스트, TestFlight 제외)</summary>
    public static bool IsStoreRelease(StoreEvent e) =>
        e.IsPublished && (string.IsNullOrEmpty(e.Track) || e.Track == "production");

    private static string DescribeKey(AppConfig cfg, string key)
    {
        var t = cfg.Targets.FirstOrDefault(x => x.Key == key);
        if (t != null) return $"{t.Name} {Messages.OsName(t.Platform)}";
        return key;
    }
}
