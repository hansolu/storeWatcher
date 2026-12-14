using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoreWatcher.Services;

/// <summary>
/// Google Play Developer API (서비스 계정 JSON 키 인증).
/// - 앱 목록: Play Developer Reporting API apps:search
/// - 릴리스 상태: androidpublisher v3 applications/{pkg}/tracks/{track}/releases
///   (DRAFT / NOT_SENT_FOR_REVIEW / IN_REVIEW / APPROVED_NOT_PUBLISHED / NOT_APPROVED / PUBLISHED)
/// </summary>
public sealed class GooglePlayApi
{
    private const string Scopes =
        "https://www.googleapis.com/auth/androidpublisher https://www.googleapis.com/auth/playdeveloperreporting";

    private readonly string _clientEmail;
    private readonly string _privateKeyPem;
    private readonly string _tokenUri;
    private string? _token;
    private DateTime _tokenExpires;

    public string ClientEmail => _clientEmail;

    public GooglePlayApi(string serviceAccountJson)
    {
        using var doc = JsonDocument.Parse(serviceAccountJson);
        var r = doc.RootElement;
        if (!r.TryGetProperty("type", out var type) || type.GetString() != "service_account")
            throw new ArgumentException("서비스 계정 JSON 키 파일이 아니에요. (type: service_account 필요)");
        _clientEmail = r.GetProperty("client_email").GetString()!;
        _privateKeyPem = r.GetProperty("private_key").GetString()!;
        _tokenUri = r.TryGetProperty("token_uri", out var tu) ? tu.GetString()! : "https://oauth2.googleapis.com/token";
    }

    /// <summary>OAuth 토큰 요청용 서명된 JWT 생성 (RS256)</summary>
    public string CreateAssertion(DateTimeOffset now)
    {
        var header = Http.B64Url("""{"alg":"RS256","typ":"JWT"}""");
        var payload = Http.B64Url(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["iss"] = _clientEmail,
            ["scope"] = Scopes,
            ["aud"] = _tokenUri,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(60).ToUnixTimeSeconds(),
        }));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(_privateKeyPem);
        var sig = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{payload}.{Http.B64Url(sig)}";
    }

    private async Task<string> TokenAsync(CancellationToken ct)
    {
        if (_token != null && DateTime.UtcNow < _tokenExpires) return _token;

        using var resp = await Http.Client.PostAsync(_tokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
            ["assertion"] = CreateAssertion(DateTimeOffset.UtcNow),
        }), ct);
        await Http.EnsureOkAsync(resp, "Google 인증", ct);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        _token = doc.RootElement.GetProperty("access_token").GetString();
        _tokenExpires = DateTime.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32() - 120);
        return _token!;
    }

    /// <summary>한도를 넘으면 이 시각까지는 요청하지 않음 (계속 두드려서 한도를 더 쓰지 않게)</summary>
    private DateTime _quotaUntil;
    /// <summary>한도 대기 끝 시각 (UTC). 상태 파일에 저장해 다시 켜도 이어서 쉼</summary>
    public DateTime QuotaUntil { get => _quotaUntil; set => _quotaUntil = value; }
    /// <summary>앱이 많아도 한꺼번에 몰아 보내지 않게</summary>
    private readonly SemaphoreSlim _concurrency = new(4, 4);
    public static readonly TimeSpan QuotaBackoff = TimeSpan.FromMinutes(30);

    private async Task<JsonDocument> GetAsync(string url, string what, CancellationToken ct)
    {
        if (DateTime.UtcNow < _quotaUntil) throw new QuotaExceededException(what, System.Net.HttpStatusCode.TooManyRequests);
        await _concurrency.WaitAsync(ct);
        try
        {
            if (DateTime.UtcNow < _quotaUntil) throw new QuotaExceededException(what, System.Net.HttpStatusCode.TooManyRequests);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(ct));
            using var resp = await Http.Client.SendAsync(req, ct);
            try { await Http.EnsureOkAsync(resp, what, ct); }
            catch (QuotaExceededException) { _quotaUntil = DateTime.UtcNow + QuotaBackoff; throw; }
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        }
        finally { _concurrency.Release(); }
    }

    /// <summary>이 서비스 계정이 접근 가능한 앱 목록 (packageName, displayName)</summary>
    public async Task<List<(string Package, string Name)>> ListAppsAsync(CancellationToken ct = default)
    {
        var list = new List<(string, string)>();
        string? page = null;
        do
        {
            var url = "https://playdeveloperreporting.googleapis.com/v1beta1/apps:search?pageSize=1000" +
                      (page != null ? $"&pageToken={Uri.EscapeDataString(page)}" : "");
            using var doc = await GetAsync(url, "Google Play 앱 목록 조회", ct);
            if (doc.RootElement.TryGetProperty("apps", out var apps))
            {
                foreach (var a in apps.EnumerateArray())
                {
                    var pkg = a.GetProperty("packageName").GetString()!;
                    var name = a.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? pkg : pkg;
                    list.Add((pkg, name));
                }
            }
            page = doc.RootElement.TryGetProperty("nextPageToken", out var np) ? np.GetString() : null;
        } while (!string.IsNullOrEmpty(page));
        return list;
    }

    /// <summary>트랙 1개의 릴리스 상태 → 공개(Live) / 진행 중(Pending)</summary>
    public async Task<Snapshot> GetTrackAsync(string package, string track, CancellationToken ct = default)
    {
        var url = $"https://androidpublisher.googleapis.com/androidpublisher/v3/applications/{Uri.EscapeDataString(package)}/tracks/{Uri.EscapeDataString(track)}/releases";
        using var doc = await GetAsync(url, $"Google Play 릴리스 조회({track})", ct);
        return ParseReleases(doc.RootElement, track);
    }

    public static Snapshot ParseReleases(JsonElement root, string track)
    {
        var releases = new List<ReleaseInfo>();
        if (root.TryGetProperty("releases", out var arr))
        {
            foreach (var r in arr.EnumerateArray())
            {
                var name = r.TryGetProperty("releaseName", out var n) ? n.GetString() : null;
                var codes = r.TryGetProperty("activeArtifacts", out var aa)
                    ? aa.EnumerateArray()
                        .Select(x => x.TryGetProperty("versionCode", out var vc) ? vc.ToString() : null)
                        .Where(x => x != null).Select(x => long.Parse(x!)).ToList()
                    : new List<long>();
                var raw = r.TryGetProperty("releaseLifecycleState", out var st) ? st.GetString() : null;

                releases.Add(new ReleaseInfo
                {
                    Version = VersionFromName(name),
                    Build = codes.Count > 0 ? codes.Max().ToString() : null,
                    State = MapState(raw),
                    RawState = raw,
                    Track = track,
                });
            }
        }

        long B(ReleaseInfo r) => long.TryParse(r.Build, out var b) ? b : 0;

        var live = releases.Where(r => r.State == ReleaseState.Live).OrderByDescending(B).FirstOrDefault();
        var pending = releases
            .Where(r => r.State != ReleaseState.Live && (live == null || B(r) > B(live)))
            .OrderByDescending(B)
            .FirstOrDefault();

        return new Snapshot { Found = true, Live = live, Pending = pending };
    }

    /// <summary>릴리스 이름 기본값 "123 (1.2.3)" 형태면 버전명만 추출</summary>
    public static string? VersionFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var m = Regex.Match(name, @"^\s*\d+\s*\((.+)\)\s*$");
        return m.Success ? m.Groups[1].Value : name.Trim();
    }

    public static ReleaseState MapState(string? raw) => raw switch
    {
        "RELEASE_LIFECYCLE_STATE_PUBLISHED" => ReleaseState.Live,
        "RELEASE_LIFECYCLE_STATE_IN_REVIEW" => ReleaseState.InReview,
        "RELEASE_LIFECYCLE_STATE_APPROVED_NOT_PUBLISHED" => ReleaseState.Approved,
        "RELEASE_LIFECYCLE_STATE_NOT_APPROVED" => ReleaseState.Rejected,
        "RELEASE_LIFECYCLE_STATE_DRAFT" or "RELEASE_LIFECYCLE_STATE_NOT_SENT_FOR_REVIEW" => ReleaseState.Draft,
        _ => ReleaseState.Unknown,
    };
}
