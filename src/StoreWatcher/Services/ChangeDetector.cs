namespace StoreWatcher.Services;

/// <summary>이전/현재 스냅샷을 비교해 알림할 이벤트를 만든다.</summary>
public static class ChangeDetector
{
    /// <param name="prev">null 이면 처음 등록 → 이벤트 없음(기준값만 저장)</param>
    public static List<StoreEvent> Compare(WatchTarget t, Snapshot? prev, Snapshot cur, string? track, bool includeReview)
    {
        var events = new List<StoreEvent>();
        if (prev == null) return events;

        StoreEvent Make(EventKind kind, ReleaseInfo? r) => new()
        {
            Kind = kind,
            Platform = t.Platform,
            AppKey = t.AppKey,
            AppName = string.IsNullOrEmpty(t.Name) ? cur.Title ?? t.AppKey : t.Name,
            Version = r?.Version,
            Build = r?.Build,
            Track = track,
            Url = cur.Url ?? prev.Url,
        };

        // 스토어에서 내려감 (공개 스토어 모드)
        if (prev.Found && !cur.Found)
        {
            events.Add(Make(EventKind.Removed, prev.Live));
            return events;
        }

        // 공개 릴리스 변경 → 등록/업데이트
        if (cur.Live != null && LiveChanged(prev, cur))
        {
            var kind = IsTestTrack(track) ? EventKind.TestBuild
                : prev.Live == null || !prev.Found ? EventKind.Registered : EventKind.Updated;
            var e = Make(kind, cur.Live);
            e.PreviousVersion = prev.Live?.Version;
            events.Add(e);
        }

        // 진행 중 릴리스(심사) 변경
        if (includeReview && cur.Pending != null && !cur.Pending.SameAs(prev.Pending))
        {
            EventKind? kind = cur.Pending.State switch
            {
                ReleaseState.InReview => EventKind.InReview,
                ReleaseState.Approved => EventKind.Approved,
                ReleaseState.Rejected => EventKind.Rejected,
                _ => null, // 작성 중 등은 알리지 않음
            };
            if (kind != null) events.Add(Make(kind.Value, cur.Pending));
        }

        return events;
    }

    /// <summary>스토어 공개가 아니라 테스터용 빌드인 트랙 (지금은 TestFlight)</summary>
    public static bool IsTestTrack(string? track) => track == Watcher.TestFlightTrack;

    private static bool LiveChanged(Snapshot prev, Snapshot cur)
    {
        var p = prev.Live;
        var c = cur.Live!;
        if (p == null || !prev.Found) return true;
        if (p.Version != c.Version || p.Build != c.Build) return true;
        // 공개 스토어 모드: 빌드 번호를 모르니 업데이트 날짜로 판단
        // (계정 앱은 날짜를 공개 페이지에서 따로 가져오므로 날짜만 바뀐 건 업데이트가 아님)
        return c.Build == null && cur.StoreDateVersion == null && prev.StoreDateVersion == null
            && prev.StoreDate != null && cur.StoreDate != null && prev.StoreDate != cur.StoreDate;
    }
}
