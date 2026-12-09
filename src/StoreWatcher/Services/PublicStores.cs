using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StoreWatcher.Services;

/// <summary>
/// 계정 없이 공개 스토어 정보 조회.
/// - Google Play: 공개 페이지 파싱 (공식 API 아님 → 구조 변경 시 경로 수정 필요)
/// - App Store: iTunes Lookup API (반영이 몇 시간 늦을 수 있음)
/// 빌드 번호와 심사 상태는 알 수 없음.
/// </summary>
public static class PublicStores
{
    private static readonly Regex ScriptRx = new(@"AF_initDataCallback[\s\S]*?</script", RegexOptions.Compiled);
    private static readonly Regex KeyRx = new(@"(ds:.*?)'", RegexOptions.Compiled);
    private static readonly Regex ValueRx = new(@"data:([\s\S]*?), sideChannel: {}}\);</", RegexOptions.Compiled);

    public static Task<Snapshot> FetchAsync(Platform p, string appKey, string lang, string country, CancellationToken ct = default) =>
        p == Platform.GooglePlay ? FetchPlayAsync(appKey, lang, country, ct) : FetchAppleAsync(appKey, country, ct);

    // ───────────── Google Play ─────────────

    public static async Task<Snapshot> FetchPlayAsync(string package, string lang, string country, CancellationToken ct = default)
    {
        var url = $"https://play.google.com/store/apps/details?id={Uri.EscapeDataString(package)}&hl={lang}&gl={country}";
        using var resp = await Http.Client.GetAsync(url, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
            return new Snapshot { Found = false, Url = url };
        await Http.EnsureOkAsync(resp, "Google Play 페이지 조회", ct);
        return ParsePlay(await resp.Content.ReadAsStringAsync(ct), url);
    }

    public static Snapshot ParsePlay(string html, string url)
    {
        JsonNode? ds5 = null;
        foreach (Match m in ScriptRx.Matches(html))
        {
            var key = KeyRx.Match(m.Value);
            if (!key.Success || key.Groups[1].Value != "ds:5") continue;
            var val = ValueRx.Match(m.Value);
            if (!val.Success) continue;
            ds5 = JsonNode.Parse(val.Groups[1].Value);
            break;
        }

        var d = ds5?[1]?[2] ?? throw new InvalidOperationException("Google Play 페이지 구조를 해석하지 못했어요 (ds:5 없음).");

        return new Snapshot
        {
            Found = true,
            Title = Str(d, 0, 0),
            Live = new ReleaseInfo { Version = Str(d, 140, 0, 0, 0), State = ReleaseState.Live, RawState = "PUBLIC" },
            StoreDate = Long(d, 145, 0, 1, 0),
            ReleaseNotes = CleanHtml(Str(d, 144, 1, 1)),
            Url = url,
        };
    }

    private static JsonNode? Get(JsonNode? n, params int[] path)
    {
        foreach (var i in path)
        {
            if (n is not JsonArray a || i >= a.Count) return null;
            n = a[i];
        }
        return n;
    }

    private static string? Str(JsonNode n, params int[] path) =>
        Get(n, path) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static long? Long(JsonNode n, params int[] path) =>
        Get(n, path) is JsonValue v && v.TryGetValue<long>(out var l) ? l : null;

    private static string? CleanHtml(string? s) =>
        s is null ? null : WebUtility.HtmlDecode(Regex.Replace(s.Replace("<br>", "\n"), "<.*?>", "")).Trim();

    // ───────────── App Store ─────────────

    public static async Task<Snapshot> FetchAppleAsync(string bundleId, string country, CancellationToken ct = default)
    {
        // _ 파라미터: CDN 캐시 회피용
        var url = $"https://itunes.apple.com/lookup?bundleId={Uri.EscapeDataString(bundleId)}&country={country}&_={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        using var resp = await Http.Client.GetAsync(url, ct);
        await Http.EnsureOkAsync(resp, "App Store 조회", ct);
        return ParseApple(await resp.Content.ReadAsStringAsync(ct));
    }

    public static Snapshot ParseApple(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var results = doc.RootElement.GetProperty("results");
        if (results.GetArrayLength() == 0) return new Snapshot { Found = false };

        var r = results[0];
        long? date = null;
        if (r.TryGetProperty("currentVersionReleaseDate", out var dt) && DateTimeOffset.TryParse(dt.GetString(), out var dto))
            date = dto.ToUnixTimeSeconds();

        return new Snapshot
        {
            Found = true,
            Title = r.TryGetProperty("trackName", out var t) ? t.GetString() : null,
            Live = new ReleaseInfo
            {
                Version = r.TryGetProperty("version", out var v) ? v.GetString() : null,
                State = ReleaseState.Live,
                RawState = "PUBLIC",
            },
            StoreDate = date,
            ReleaseNotes = r.TryGetProperty("releaseNotes", out var n) ? n.GetString()?.Trim() : null,
            Url = r.TryGetProperty("trackViewUrl", out var u) ? u.GetString()?.Split('?')[0] : null,
        };
    }
}
