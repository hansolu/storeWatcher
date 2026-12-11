namespace StoreWatcher.Services;

/// <summary>현황 탭에서 앱(이름별 묶음)을 보여줄 순서</summary>
public static class StatusOrder
{
    /// <summary>
    /// 앱의 마지막 업데이트 시각: 모든 플랫폼·트랙 중 스토어 공개 시각(StoreDate)과
    /// 감지된 변경 기록(History)의 날짜 중 가장 최근. 모르면 null
    /// </summary>
    public static DateTime? LastUpdate(IEnumerable<WatchTarget> group, AppConfig cfg, AppState state)
    {
        DateTime? best = null;
        void Take(DateTime d) { if (best == null || d > best) best = d; }

        foreach (var t in group)
        {
            var account = t.AccountId == null ? null : cfg.Accounts.FirstOrDefault(a => a.Id == t.AccountId);
            foreach (var track in Watcher.TracksFor(t, account))
                if (state.Snapshots.TryGetValue(Watcher.SnapshotKey(t, track), out var s) && s.StoreDate is { } u)
                    Take(DateTimeOffset.FromUnixTimeSeconds(u).LocalDateTime);
            foreach (var e in state.History)
                if (e.Platform == t.Platform && e.AppKey == t.AppKey) Take(e.Date);
        }
        return best;
    }

    /// <summary>켜진 앱을 이름으로 묶어 정렬. 최근순은 날짜를 모르는 앱을 뒤로, 같으면 이름순</summary>
    public static List<(string Name, List<WatchTarget> Targets, DateTime? LastUpdate)> Groups(
        AppConfig cfg, AppState state, StatusSortMode mode)
    {
        var groups = cfg.Targets.Where(t => t.Enabled)
            .GroupBy(t => t.Name)
            .Select(g => (Name: g.Key, Targets: g.OrderBy(t => t.Platform).ToList(), LastUpdate: LastUpdate(g, cfg, state)))
            .ToList();

        var byName = StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, ignoreCase: true);
        return mode == StatusSortMode.Name
            ? groups.OrderBy(g => g.Name, byName).ToList()
            : groups.OrderByDescending(g => g.LastUpdate.HasValue)
                .ThenByDescending(g => g.LastUpdate)
                .ThenBy(g => g.Name, byName)
                .ToList();
    }
}
