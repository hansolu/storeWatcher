using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StoreWatcher.Services;

/// <summary>
/// App Store Connect API (API 키: Issuer ID + Key ID + .p8 개인키, ES256 JWT).
/// - 앱 목록: /v1/apps
/// - 버전 상태: /v1/apps/{id}/appStoreVersions (+ build 포함 → 빌드 번호)
/// </summary>
public sealed class AppStoreConnectApi
{
    private const string Base = "https://api.appstoreconnect.apple.com";
    private readonly string _issuerId, _keyId, _p8;
    private string? _token;
    private DateTime _tokenExpires;

    public AppStoreConnectApi(string issuerId, string keyId, string p8Pem)
    {
        _issuerId = issuerId.Trim();
        _keyId = keyId.Trim();
        _p8 = p8Pem.Trim();
        using var test = ECDsa.Create();
        test.ImportFromPem(_p8); // 키 형식 검증
    }

    public string CreateToken(DateTimeOffset now)
    {
        var header = Http.B64Url(JsonSerializer.Serialize(new { alg = "ES256", kid = _keyId, typ = "JWT" }));
        var payload = Http.B64Url(JsonSerializer.Serialize(new
        {
            iss = _issuerId,
            iat = now.ToUnixTimeSeconds(),
            exp = now.AddMinutes(19).ToUnixTimeSeconds(), // 최대 20분
            aud = "appstoreconnect-v1",
        }));
        using var ec = ECDsa.Create();
        ec.ImportFromPem(_p8);
        // .NET 기본 서명 포맷(IEEE P1363, r||s)이 JWT ES256 형식과 동일
        var sig = ec.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256);
        return $"{header}.{payload}.{Http.B64Url(sig)}";
    }

    private string Token()
    {
        if (_token == null || DateTime.UtcNow >= _tokenExpires)
        {
            _token = CreateToken(DateTimeOffset.UtcNow);
            _tokenExpires = DateTime.UtcNow.AddMinutes(15);
        }
        return _token;
    }

    private async Task<JsonDocument> GetAsync(string pathAndQuery, string what, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Base + pathAndQuery);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        using var resp = await Http.Client.SendAsync(req, ct);
        await Http.EnsureOkAsync(resp, what, ct);
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>계정의 앱 목록 (App ID, 번들 ID, 이름)</summary>
    public async Task<List<(string AppId, string BundleId, string Name)>> ListAppsAsync(CancellationToken ct = default)
    {
        var list = new List<(string, string, string)>();
        string? next = "/v1/apps?limit=200&fields[apps]=name,bundleId";
        while (next != null)
        {
            using var doc = await GetAsync(next, "App Store Connect 앱 목록 조회", ct);
            foreach (var a in doc.RootElement.GetProperty("data").EnumerateArray())
            {
                var attr = a.GetProperty("attributes");
                list.Add((a.GetProperty("id").GetString()!, attr.GetProperty("bundleId").GetString()!, attr.GetProperty("name").GetString()!));
            }
            next = doc.RootElement.TryGetProperty("links", out var links) && links.TryGetProperty("next", out var n) && n.GetString() is { } url
                ? url.Replace(Base, "")
                : null;
        }
        return list;
    }

    public async Task<Snapshot> GetVersionsAsync(string appId, string platform = "IOS", CancellationToken ct = default)
    {
        var q = $"/v1/apps/{appId}/appStoreVersions?limit=10&filter[platform]={platform}&include=build" +
                "&fields[appStoreVersions]=versionString,appVersionState,appStoreState,createdDate,build" +
                "&fields[builds]=version,uploadedDate";
        using var doc = await GetAsync(q, "App Store Connect 버전 조회", ct);
        return ParseVersions(doc.RootElement);
    }

    public static Snapshot ParseVersions(JsonElement root)
    {
        // included builds: id → 빌드 번호(CFBundleVersion)
        var builds = new Dictionary<string, string>();
        if (root.TryGetProperty("included", out var inc))
            foreach (var b in inc.EnumerateArray())
                if (b.GetProperty("type").GetString() == "builds" &&
                    b.GetProperty("attributes").TryGetProperty("version", out var bv))
                    builds[b.GetProperty("id").GetString()!] = bv.GetString()!;

        var versions = new List<(DateTimeOffset Created, ReleaseInfo Info)>();
        foreach (var v in root.GetProperty("data").EnumerateArray())
        {
            var a = v.GetProperty("attributes");
            var raw = a.TryGetProperty("appVersionState", out var s) && s.ValueKind == JsonValueKind.String
                ? s.GetString()
                : a.TryGetProperty("appStoreState", out var s2) ? s2.GetString() : null;

            string? buildNo = null;
            if (v.TryGetProperty("relationships", out var rel) && rel.TryGetProperty("build", out var br) &&
                br.TryGetProperty("data", out var bd) && bd.ValueKind == JsonValueKind.Object)
                builds.TryGetValue(bd.GetProperty("id").GetString()!, out buildNo);

            DateTimeOffset.TryParse(a.TryGetProperty("createdDate", out var cd) ? cd.GetString() : null, out var created);

            versions.Add((created, new ReleaseInfo
            {
                Version = a.TryGetProperty("versionString", out var vs) ? vs.GetString() : null,
                Build = buildNo,
                State = MapState(raw),
                RawState = raw,
            }));
        }

        var ordered = versions.OrderByDescending(x => x.Created).ToList();
        var live = ordered.FirstOrDefault(x => x.Info.State == ReleaseState.Live);
        var pending = ordered.FirstOrDefault(x =>
            x.Info.State != ReleaseState.Live &&
            x.Info.RawState != "REPLACED_WITH_NEW_VERSION" &&
            (live.Info == null || x.Created > live.Created));

        return new Snapshot { Found = true, Live = live.Info, Pending = pending.Info };
    }

    public static ReleaseState MapState(string? raw) => raw switch
    {
        "READY_FOR_DISTRIBUTION" or "READY_FOR_SALE" => ReleaseState.Live,
        "WAITING_FOR_REVIEW" or "IN_REVIEW" or "READY_FOR_REVIEW" => ReleaseState.InReview,
        "PENDING_DEVELOPER_RELEASE" or "PENDING_APPLE_RELEASE" or "ACCEPTED" or "PROCESSING_FOR_DISTRIBUTION"
            or "PROCESSING_FOR_APP_STORE" => ReleaseState.Approved,
        "REJECTED" or "METADATA_REJECTED" or "INVALID_BINARY" => ReleaseState.Rejected,
        "PREPARE_FOR_SUBMISSION" or "DEVELOPER_REJECTED" or "WAITING_FOR_EXPORT_COMPLIANCE" => ReleaseState.Draft,
        _ => ReleaseState.Unknown,
    };
}
