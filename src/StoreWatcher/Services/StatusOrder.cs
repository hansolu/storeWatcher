namespace StoreWatcher.Services;

/// <summary>현황 탭에서 앱(플랫폼별)을 보여줄 순서</summary>
public static class StatusOrder
{
    /// <summary>
    /// 앱의 마지막 업데이트 시각: 모든 플랫폼·트랙 중 스토어 공개 시각(StoreDate)과
    /// 감지된 변경 기록(History)의 날짜 중 가장 최근. 모르면 null
    /// </summary>
    public static DateTime? LastUpdate(IEnumerable<WatchTarget> group, AppConfig cfg, AppState state)
    {
        DateTime? best = null;
        foreach (var t in group)
        {
            var account = t.AccountId == null ? null : cfg.Accounts.FirstOrDefault(a => a.Id == t.AccountId);
            foreach (var track in Watcher.TracksFor(t, account))
                if (LastUpdate(t, track, state) is { } d && (best == null || d > best)) best = d;
        }
        return best;
    }

    /// <summary>
    /// 한 줄(플랫폼·트랙)의 마지막 업데이트 시각: 그 줄의 스토어 공개 시각과
    /// 같은 트랙의 변경 기록 중 가장 최근. 모르면 null
    /// </summary>
    public static DateTime? LastUpdate(WatchTarget t, string? track, AppState state)
    {
        DateTime? best = null;
        void Take(DateTime d) { if (best == null || d > best) best = d; }
        static string? Norm(string? tr) => tr is null or "production" ? null : tr;

        var key = Watcher.SnapshotKey(t, track);
        if (state.Snapshots.TryGetValue(key, out var s) && s.StoreDate is { } u)
            Take(DateTimeOffset.FromUnixTimeSeconds(u).LocalDateTime);
        // 조회가 막혀 대신 읽은 공개 페이지 날짜 (더 최신 버전일 수 있음)
        if (state.PublicInfo.TryGetValue(key, out var p) && p.StoreDate is { } pu
            && Watcher.PublicIsUsable(p.Live?.Version, s?.Live?.Version))
            Take(DateTimeOffset.FromUnixTimeSeconds(pu).LocalDateTime);
        foreach (var e in state.History)
            if (e.Platform == t.Platform && e.AppKey == t.AppKey && Norm(e.Track) == Norm(track)) Take(e.Date);
        return best;
    }

    /// <summary>한 플랫폼 앱의 마지막 업데이트 시각 (그 앱의 모든 트랙 중 가장 최근)</summary>
    public static DateTime? AppLastUpdate(WatchTarget t, AppConfig cfg, AppState state) => LastUpdate(new[] { t }, cfg, state);

    /// <summary>
    /// 켜진 앱을 플랫폼별로 따로(AOS - A, iOS - A) 정렬.
    /// 최근순은 날짜를 모르는 앱을 뒤로, 같으면 이름순. 이름이 같으면 AOS 다음 iOS
    /// </summary>
    public static List<(WatchTarget Target, DateTime? LastUpdate)> Entries(AppConfig cfg, AppState state, StatusSortMode mode)
    {
        var items = cfg.Targets.Where(t => t.Enabled)
            .Select(t => (Target: t, LastUpdate: AppLastUpdate(t, cfg, state)))
            .ToList();

        var byName = StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, ignoreCase: true);
        return mode == StatusSortMode.Name
            ? items.OrderBy(e => e.Target.Name, byName).ThenBy(e => e.Target.Platform).ToList()
            : items.OrderByDescending(e => e.LastUpdate.HasValue)
                .ThenByDescending(e => e.LastUpdate)
                .ThenBy(e => e.Target.Name, byName)
                .ThenBy(e => e.Target.Platform)
                .ToList();
    }
}
