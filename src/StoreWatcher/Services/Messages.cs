using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoreWatcher.Services;

/// <summary>알림 문구, 보고 양식 채우기, Slack 전송</summary>
public static class Messages
{
    /// <summary>현황 왼쪽에 크게 쓰는 짧은 표시: iOS / AOS</summary>
    public static string PlatformTag(Platform p) => p == Platform.AppStore ? "iOS" : "AOS";

    public static string PlatformName(Platform p) => p == Platform.GooglePlay ? "Google Play" : "App Store";

    public static string KindName(EventKind k) => k switch
    {
        EventKind.Registered => "신규 등록",
        EventKind.Updated => "업데이트",
        EventKind.InReview => "심사 중",
        EventKind.Approved => "심사 승인(출시 대기)",
        EventKind.Rejected => "심사 거절",
        EventKind.Removed => "스토어에서 내려감",
        EventKind.TestBuild => "새 테스트 빌드",
        _ => k.ToString(),
    };

    /// <summary>이벤트의 종류 이름. TestFlight 심사는 '베타 심사'로 구분.</summary>
    public static string KindName(StoreEvent e) => e.Track == Watcher.TestFlightTrack
        ? e.Kind switch
        {
            EventKind.InReview => "베타 심사 중",
            EventKind.Approved => "베타 심사 승인",
            EventKind.Rejected => "베타 심사 거절",
            _ => KindName(e.Kind),
        }
        : KindName(e.Kind);

    public static string StateName(ReleaseState s) => s switch
    {
        ReleaseState.Draft => "제출 준비",
        ReleaseState.InReview => "심사 중",
        ReleaseState.Approved => "승인(출시 대기)",
        ReleaseState.Rejected => "거절",
        ReleaseState.Live => "공개",
        _ => "알 수 없음",
    };

    public static string Title(StoreEvent e) => $"[{KindName(e)}] {e.AppName} · {PlatformName(e.Platform)}{TrackSuffix(e.Track)}";

    /// <summary>트랙 표시 (production·기본은 생략). 예: " TestFlight", " (internal)"</summary>
    public static string TrackSuffix(string? track) => track switch
    {
        null or "" or "production" => "",
        Watcher.TestFlightTrack => " TestFlight",
        _ => $" ({track})",
    };

    private static string V(string? v) => string.IsNullOrWhiteSpace(v) ? "-" : v;

    /// <summary>알림 본문 (종류/플랫폼/날짜/버전/빌드 + 예약 메모)</summary>
    public static string Body(StoreEvent e)
    {
        var sb = new StringBuilder();
        var kind = KindName(e);
        if (e.Kind == EventKind.Updated && !string.IsNullOrEmpty(e.PreviousVersion) && e.PreviousVersion != e.Version)
            kind += $" ({e.PreviousVersion} → {e.Version})";
        sb.AppendLine($"종류: {kind}");
        sb.AppendLine($"플랫폼: {PlatformName(e.Platform)}" + (e.Track switch
        {
            null or "" => "",
            Watcher.TestFlightTrack => " TestFlight",
            _ => $" ({e.Track})",
        }));
        sb.AppendLine($"날짜: {DateText(e)}");
        sb.AppendLine($"버전: {V(e.Version)}");
        sb.Append($"빌드: {V(e.Build)}");
        if (!string.IsNullOrWhiteSpace(e.Memo)) sb.Append($"\n📝 {e.Memo}");
        if (e.WaitingFor != null) sb.Append($"\n⏳ 아직 대기: {e.WaitingFor}");
        if (e.Reports.Count > 0) sb.Append($"\n📋 보고문 {e.Reports.Count}개 준비됨: {string.Join(", ", e.Reports.Select(r => r.TemplateName))}");
        return sb.ToString();
    }

    /// <summary>알림 전체를 붙여넣기 좋은 글로 (제목·본문·링크·완성된 보고문). 여러 건은 빈 줄로 나눔</summary>
    public static string FullText(IEnumerable<StoreEvent> events) =>
        string.Join("\n\n", events.Select(e =>
        {
            var sb = new StringBuilder();
            sb.AppendLine(Title(e));
            sb.Append(Body(e));
            if (e.Url != null) sb.Append($"\n{e.Url}");
            foreach (var r in e.Reports) sb.Append($"\n\n[{r.TemplateName}]\n{r.Text.TrimEnd()}");
            return sb.ToString();
        }));

    /// <summary>완성된 보고문만 (여러 개면 빈 줄로 나눔)</summary>
    public static string ReportsText(IEnumerable<StoreEvent> events) =>
        string.Join("\n\n", events.SelectMany(e => e.Reports).Select(r => r.Text.TrimEnd()));

    public static string DateText(StoreEvent e) =>
        e.Date.ToString("yyyy-MM-dd HH:mm") + (e.DateFromStore ? "" : " (감지 시각)");

    public static string OsName(Platform p) => p == Platform.GooglePlay ? "AOS" : "iOS";

    /// <summary>이벤트 1건으로 양식 채우기 (최근 알림에서 복사할 때)</summary>
    public static string Fill(MessageTemplate t, StoreEvent e) => Fill(t.Body, e);

    public static string Fill(string body, StoreEvent? e)
    {
        var lines = e == null || !e.IsPublished && e.Version == null
            ? new List<ReportLine>()
            : new List<ReportLine> { new(e.AppName, e.Platform, e.Version, e.Build, e.Date, null) };
        return Render(body, lines, e?.Memo, e);
    }

    /// <summary>예약 결과(여러 앱·플랫폼)로 양식 채우기</summary>
    public static string Fill(MessageTemplate t, Reservation r)
    {
        // 앱 순서: 예약에서 선택한 순서
        var order = r.TargetKeys.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i);
        var lines = r.Hits
            .OrderBy(h => order.GetValueOrDefault(h.TargetKey, 999))
            .Select(h => new ReportLine(h.AppName, h.Platform, h.Version, h.Build, h.Date, r.PlatformMemo(h.Platform)))
            .ToList();
        return Render(t.Body, lines, r.Memo, null);
    }

    public sealed record ReportLine(string App, Platform Platform, string? Version, string? Build, DateTime Date, string? PlatformMemo);

    private static readonly Regex AppLoop = new(@"\{앱목록\}([\s\S]*?)\{/앱목록\}", RegexOptions.Compiled);
    private static readonly Regex PlatformLoop = new(@"\{플랫폼목록\}([\s\S]*?)\{/플랫폼목록\}", RegexOptions.Compiled);

    /// <summary>
    /// 양식 렌더링.
    /// {앱목록}…{/앱목록}: 앱마다 반복 (같은 앱 이름끼리 묶음)
    /// {플랫폼목록}…{/플랫폼목록}: 그 앱의 스토어마다 반복 (AOS → iOS 순)
    /// </summary>
    public static string Render(string body, IReadOnlyList<ReportLine> lines, string? commonMemo, StoreEvent? e)
    {
        string PlatformBlock(string block, IEnumerable<ReportLine> ls) => string.Concat(
            ls.OrderBy(l => l.Platform).Select(l => Scalars(block, l, commonMemo, e)));

        var text = AppLoop.Replace(body, m => string.Concat(
            lines.GroupBy(l => l.App).Select(g =>
            {
                var block = PlatformLoop.Replace(m.Groups[1].Value, pm => PlatformBlock(pm.Groups[1].Value, g));
                return Scalars(block, g.First(), commonMemo, e);
            })));
        // 앱 반복 밖의 플랫폼 반복 → 모든 줄
        text = PlatformLoop.Replace(text, pm => PlatformBlock(pm.Groups[1].Value, lines));
        text = Scalars(text, lines.FirstOrDefault(), commonMemo, e);

        // 빈 줄 3개 이상은 2개로
        return Regex.Replace(text, @"\n{4,}", "\n\n\n").TrimEnd() + "\n";
    }

    private static string Scalars(string text, ReportLine? l, string? commonMemo, StoreEvent? e)
    {
        var memo = commonMemo ?? e?.Memo ?? "";
        var map = new Dictionary<string, string>
        {
            ["{오늘}"] = DateTime.Now.ToString("yyyy-MM-dd"),
            ["{앱}"] = l?.App ?? e?.AppName ?? "",
            ["{OS}"] = l != null ? OsName(l.Platform) : e != null ? OsName(e.Platform) : "",
            ["{플랫폼}"] = l != null ? PlatformName(l.Platform) : e != null ? PlatformName(e.Platform) : "",
            ["{버전}"] = l?.Version ?? e?.Version ?? "",
            ["{빌드}"] = l?.Build ?? e?.Build ?? "",
            ["{날짜}"] = (l?.Date ?? e?.Date)?.ToString("yyyy-MM-dd") ?? "",
            ["{일시}"] = (l?.Date ?? e?.Date)?.ToString("yyyy-MM-dd HH:mm") ?? "",
            ["{플랫폼메모}"] = l?.PlatformMemo ?? memo,
            ["{메모}"] = memo,
            ["{종류}"] = e != null ? KindName(e) : "",
            ["{이전버전}"] = e?.PreviousVersion ?? "",
            ["{트랙}"] = e?.Track ?? "",
            ["{감지시각}"] = e?.DetectedAt.ToString("yyyy-MM-dd HH:mm") ?? "",
            ["{링크}"] = e?.Url ?? "",
        };
        var sb = new StringBuilder(text);
        foreach (var (k, v) in map) sb.Replace(k, v);
        return sb.ToString();
    }

    // ───────────── Slack ─────────────

    public static async Task SendSlackAsync(string webhookUrl, StoreEvent e, CancellationToken ct = default)
    {
        var text = $"*{Title(e)}*\n{Body(e)}";
        if (e.Url != null) text += $"\n<{e.Url}|스토어에서 보기>";
        foreach (var r in e.Reports) text += $"\n*{r.TemplateName}*\n```{r.Text}```";
        await PostSlackAsync(webhookUrl, text, ct);
    }

    public static async Task PostSlackAsync(string webhookUrl, string text, CancellationToken ct = default)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new { text }), Encoding.UTF8, "application/json");
        using var resp = await Http.Client.PostAsync(webhookUrl, content, ct);
        await Http.EnsureOkAsync(resp, "Slack 전송", ct);
    }
}
