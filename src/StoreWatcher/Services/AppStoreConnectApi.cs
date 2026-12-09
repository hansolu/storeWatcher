using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StoreWatcher.Services;

/// <summary>
/// App Store Connect API (API 키: Issuer ID + Key ID + .p8 개인키, ES256 JWT).
/// - 앱 목록: /v1/apps
/// - 버전 상태: /v1/apps/{id}/appStoreVersions (+ build 포함 → 빌드 번호)
/// - TestFlight: /v1/builds?filter[app]={id} (+ preReleaseVersion, buildBetaDetail)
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

    /// <summary>
    /// TestFlight 빌드. Live = 처리 완료된 최신 빌드(테스터가 받을 수 있는 빌드),
    /// Pending = 그 빌드의 외부 테스트 베타 심사 상태 (심사 중·승인·거절일 때만).
    /// </summary>
    public async Task<Snapshot> GetTestFlightAsync(string appId, string platform = "IOS", CancellationToken ct = default)
    {
        var q = $"/v1/builds?filter[app]={appId}&filter[preReleaseVersion.platform]={platform}&sort=-uploadedDate&limit=10" +
                "&include=preReleaseVersion,buildBetaDetail" +
                "&fields[builds]=version,uploadedDate,processingState,expired,preReleaseVersion,buildBetaDetail" +
                "&fields[preReleaseVersions]=version" +
                "&fields[buildBetaDetails]=internalBuildState,externalBuildState";
        using var doc = await GetAsync(q, "TestFlight 빌드 조회", ct);
        return ParseTestFlight(doc.RootElement);
    }

    public static Snapshot ParseTestFlight(JsonElement root)
    {
        // included: preReleaseVersion id → 버전명, buildBetaDetail id → (내부, 외부) 상태
        var versions = new Dictionary<string, string>();
        var beta = new Dictionary<string, (string? Internal, string? External)>();
        if (root.TryGetProperty("included", out var inc))
            foreach (var x in inc.EnumerateArray())
            {
                var id = x.GetProperty("id").GetString()!;
                if (!x.TryGetProperty("attributes", out var a)) continue;
                switch (x.GetProperty("type").GetString())
                {
                    case "preReleaseVersions" when a.TryGetProperty("version", out var v):
                        versions[id] = v.GetString()!;
                        break;
                    case "buildBetaDetails":
                        beta[id] = (Str(a, "internalBuildState"), Str(a, "externalBuildState"));
                        break;
                }
            }

        string? RelId(JsonElement b, string name) =>
            b.TryGetProperty("relationships", out var rel) && rel.TryGetProperty(name, out var r) &&
            r.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object
                ? d.GetProperty("id").GetString()
                : null;

        foreach (var b in root.GetProperty("data").EnumerateArray()) // 최신 업로드 순
        {
            var a = b.GetProperty("attributes");
            if (Str(a, "processingState") != "VALID") continue; // 처리 중·실패한 빌드는 건너뜀
            if (a.TryGetProperty("expired", out var ex) && ex.ValueKind == JsonValueKind.True) continue;

            var version = RelId(b, "preReleaseVersion") is { } vid && versions.TryGetValue(vid, out var vv) ? vv : null;
            var (inState, exState) = RelId(b, "buildBetaDetail") is { } bid && beta.TryGetValue(bid, out var bs) ? bs : (null, null);
            var build = Str(a, "version");

            long? uploaded = DateTimeOffset.TryParse(Str(a, "uploadedDate"), out var up) ? up.ToUnixTimeSeconds() : null;
            var live = new ReleaseInfo
            {
                Version = version, Build = build, State = ReleaseState.Live,
                RawState = inState, Track = "testflight", Detail = BetaStateName(inState),
            };
            var exMapped = MapBetaState(exState);
            var pending = exMapped == ReleaseState.Unknown ? null : new ReleaseInfo
            {
                Version = version, Build = build, State = exMapped, RawState = exState, Track = "testflight",
            };
            return new Snapshot { Found = true, Live = live, Pending = pending, StoreDate = uploaded };
        }
        return new Snapshot { Found = true }; // 아직 사용할 수 있는 빌드 없음
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>외부 테스트 베타 심사 상태 (알릴 만한 것만)</summary>
    public static ReleaseState MapBetaState(string? raw) => raw switch
    {
        "WAITING_FOR_BETA_REVIEW" or "IN_BETA_REVIEW" => ReleaseState.InReview,
        "BETA_APPROVED" => ReleaseState.Approved,
        "BETA_REJECTED" => ReleaseState.Rejected,
        _ => ReleaseState.Unknown,
    };

    /// <summary>내부 테스트 상태 설명 (현황 표시용)</summary>
    public static string? BetaStateName(string? raw) => raw switch
    {
        "IN_BETA_TESTING" => "테스트 중",
        "READY_FOR_BETA_TESTING" => "테스트 가능",
        "MISSING_EXPORT_COMPLIANCE" => "수출 규정 정보 필요",
        "IN_EXPORT_COMPLIANCE_REVIEW" => "수출 규정 검토 중",
        "PROCESSING" => "처리 중",
        "PROCESSING_EXCEPTION" => "처리 오류",
        _ => raw,
    };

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
