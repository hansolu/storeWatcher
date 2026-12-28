using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoreWatcher;
using StoreWatcher.Services;
using Xunit;

public class ParserTests
{
    [Fact]
    public void GooglePlay_릴리스에서_공개와_진행중을_구분한다()
    {
        var json = """
        {"releases":[
          {"releaseName":"120 (1.2.0)","track":"production","activeArtifacts":[{"versionCode":120}],"releaseLifecycleState":"RELEASE_LIFECYCLE_STATE_PUBLISHED"},
          {"releaseName":"1.3.0","track":"production","activeArtifacts":[{"versionCode":130}],"releaseLifecycleState":"RELEASE_LIFECYCLE_STATE_IN_REVIEW"}
        ]}
        """;
        var s = GooglePlayApi.ParseReleases(JsonDocument.Parse(json).RootElement, "production");

        Assert.Equal("1.2.0", s.Live!.Version);
        Assert.Equal("120", s.Live.Build);
        Assert.Equal(ReleaseState.InReview, s.Pending!.State);
        Assert.Equal("130", s.Pending.Build);
    }

    [Fact]
    public void AppStoreConnect_버전과_빌드번호를_읽는다()
    {
        var json = """
        {"data":[
          {"type":"appStoreVersions","id":"v2","attributes":{"versionString":"2.1.0","appVersionState":"WAITING_FOR_REVIEW","createdDate":"2026-12-08T00:00:00Z"},
           "relationships":{"build":{"data":{"type":"builds","id":"b2"}}}},
          {"type":"appStoreVersions","id":"v1","attributes":{"versionString":"2.0.0","appVersionState":"READY_FOR_DISTRIBUTION","createdDate":"2026-11-01T00:00:00Z"},
           "relationships":{"build":{"data":{"type":"builds","id":"b1"}}}}
        ],
        "included":[
          {"type":"builds","id":"b1","attributes":{"version":"45"}},
          {"type":"builds","id":"b2","attributes":{"version":"51"}}
        ]}
        """;
        var s = AppStoreConnectApi.ParseVersions(JsonDocument.Parse(json).RootElement);

        Assert.Equal("2.0.0", s.Live!.Version);
        Assert.Equal("45", s.Live.Build);
        Assert.Equal("2.1.0", s.Pending!.Version);
        Assert.Equal("51", s.Pending.Build);
        Assert.Equal(ReleaseState.InReview, s.Pending.State);
    }

    [Fact]
    public void TestFlight_처리완료된_최신빌드와_베타심사상태를_읽는다()
    {
        var json = """
        {"data":[
          {"type":"builds","id":"b3","attributes":{"version":"53","uploadedDate":"2026-12-09T02:00:00Z","processingState":"PROCESSING","expired":false},
           "relationships":{"preReleaseVersion":{"data":{"type":"preReleaseVersions","id":"p2"}},"buildBetaDetail":{"data":{"type":"buildBetaDetails","id":"d3"}}}},
          {"type":"builds","id":"b2","attributes":{"version":"52","uploadedDate":"2026-12-08T09:00:00Z","processingState":"VALID","expired":false},
           "relationships":{"preReleaseVersion":{"data":{"type":"preReleaseVersions","id":"p2"}},"buildBetaDetail":{"data":{"type":"buildBetaDetails","id":"d2"}}}},
          {"type":"builds","id":"b1","attributes":{"version":"51","uploadedDate":"2026-12-01T09:00:00Z","processingState":"VALID","expired":false},
           "relationships":{"preReleaseVersion":{"data":{"type":"preReleaseVersions","id":"p1"}},"buildBetaDetail":{"data":{"type":"buildBetaDetails","id":"d1"}}}}
        ],
        "included":[
          {"type":"preReleaseVersions","id":"p1","attributes":{"version":"2.0.0"}},
          {"type":"preReleaseVersions","id":"p2","attributes":{"version":"2.1.0"}},
          {"type":"buildBetaDetails","id":"d2","attributes":{"internalBuildState":"IN_BETA_TESTING","externalBuildState":"IN_BETA_REVIEW"}},
          {"type":"buildBetaDetails","id":"d1","attributes":{"internalBuildState":"IN_BETA_TESTING","externalBuildState":"BETA_APPROVED"}},
          {"type":"buildBetaDetails","id":"d3","attributes":{"internalBuildState":"PROCESSING","externalBuildState":"PROCESSING"}}
        ]}
        """;
        var s = AppStoreConnectApi.ParseTestFlight(JsonDocument.Parse(json).RootElement);

        // 처리 중인 53 은 건너뛰고 52 가 최신
        Assert.Equal("2.1.0", s.Live!.Version);
        Assert.Equal("52", s.Live.Build);
        Assert.Equal("테스트 중", s.Live.Detail);
        Assert.Equal(ReleaseState.InReview, s.Pending!.State);
        Assert.Equal("52", s.Pending.Build);
    }

    [Fact]
    public void TestFlight_빌드가_없으면_Live_없음()
    {
        var s = AppStoreConnectApi.ParseTestFlight(JsonDocument.Parse("""{"data":[]}""").RootElement);
        Assert.True(s.Found);
        Assert.Null(s.Live);
    }
}

public class ChangeDetectorTests
{
    private static readonly WatchTarget T = new() { Platform = Platform.AppStore, AppKey = "com.test.game", Name = "테스트게임" };

    private static Snapshot Snap(string? liveV, string? liveB, ReleaseState? pendingState = null, string? pv = null, string? pb = null) => new()
    {
        Found = true,
        Live = liveV == null ? null : new ReleaseInfo { Version = liveV, Build = liveB, State = ReleaseState.Live },
        Pending = pendingState == null ? null : new ReleaseInfo { Version = pv, Build = pb, State = pendingState.Value },
    };

    [Fact]
    public void 처음은_기준값만_저장() =>
        Assert.Empty(ChangeDetector.Compare(T, null, Snap("1.0", "1"), null, true));

    [Fact]
    public void 첫_공개는_신규등록()
    {
        var e = Assert.Single(ChangeDetector.Compare(T, Snap(null, null, ReleaseState.Approved, "1.0", "1"), Snap("1.0", "1"), null, true));
        Assert.Equal(EventKind.Registered, e.Kind);
        Assert.Equal("1.0", e.Version);
        Assert.Equal("1", e.Build);
    }

    [Fact]
    public void 버전이_바뀌면_업데이트()
    {
        var e = Assert.Single(ChangeDetector.Compare(T, Snap("1.0", "1"), Snap("1.1", "2"), null, true));
        Assert.Equal(EventKind.Updated, e.Kind);
        Assert.Equal("1.0", e.PreviousVersion);
    }

    [Theory]
    [InlineData(ReleaseState.InReview, EventKind.InReview)]
    [InlineData(ReleaseState.Approved, EventKind.Approved)]
    [InlineData(ReleaseState.Rejected, EventKind.Rejected)]
    public void 심사_상태_변경(ReleaseState state, EventKind expected)
    {
        var e = Assert.Single(ChangeDetector.Compare(T, Snap("1.0", "1"), Snap("1.0", "1", state, "1.1", "2"), null, true));
        Assert.Equal(expected, e.Kind);
    }

    [Fact]
    public void 심사_알림_끄면_공개만()
    {
        Assert.Empty(ChangeDetector.Compare(T, Snap("1.0", "1"), Snap("1.0", "1", ReleaseState.InReview, "1.1", "2"), null, false));
    }

    [Fact]
    public void 공개스토어_모드는_날짜로_업데이트_감지()
    {
        var prev = Snap("Varies", null); prev.StoreDate = 100;
        var cur = Snap("Varies", null); cur.StoreDate = 200;
        Assert.Equal(EventKind.Updated, Assert.Single(ChangeDetector.Compare(T, prev, cur, null, true)).Kind);
    }

    [Fact]
    public void TestFlight_새빌드는_테스트빌드_이벤트()
    {
        var e = Assert.Single(ChangeDetector.Compare(T, Snap("2.1.0", "51"), Snap("2.1.0", "52"), Watcher.TestFlightTrack, true));
        Assert.Equal(EventKind.TestBuild, e.Kind);
        Assert.False(e.IsPublished);
        Assert.Equal("52", e.Build);
        Assert.Equal("[새 테스트 빌드] 테스트게임 · App Store TestFlight", Messages.Title(e));
    }

    [Fact]
    public void TestFlight_베타심사는_베타로_표시()
    {
        var e = Assert.Single(ChangeDetector.Compare(T, Snap("2.1.0", "52"), Snap("2.1.0", "52", ReleaseState.Approved, "2.1.0", "52"), Watcher.TestFlightTrack, true));
        Assert.Equal(EventKind.Approved, e.Kind);
        Assert.Equal("베타 심사 승인", Messages.KindName(e));
    }

    [Fact]
    public void TestFlight는_App_Store_계정에서_켰을때만_확인()
    {
        var t = new WatchTarget { Platform = Platform.AppStore, AppKey = "com.test.game", AppleAppId = "123" };
        var a = new Account { Platform = Platform.AppStore };
        Assert.Equal(new string?[] { null }, Watcher.TracksFor(t, a));
        a.WatchTestFlight = true;
        Assert.Equal(new string?[] { null, Watcher.TestFlightTrack }, Watcher.TracksFor(t, a));
        Assert.Equal(new string?[] { null }, Watcher.TracksFor(t, null)); // 공개 스토어 모드
    }

    [Fact]
    public void 스토어에서_사라지면_내려감()
    {
        var e = Assert.Single(ChangeDetector.Compare(T, Snap("1.0", null), new Snapshot { Found = false }, null, true));
        Assert.Equal(EventKind.Removed, e.Kind);
    }
}

public class DateRuleTests
{
    private static readonly DateTime Detected = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Local);
    private static long Unix(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds();

    [Fact]
    public void 공개시각이_열두시간_이내면_공개시각()
    {
        var store = Detected.AddHours(-11.5);
        Assert.Equal(store, Watcher.ChooseStoreDate(Detected, Unix(store), 12));
    }

    [Fact]
    public void 정확히_열두시간이면_공개시각() =>
        Assert.NotNull(Watcher.ChooseStoreDate(Detected, Unix(Detected.AddHours(-12)), 12));

    [Fact]
    public void 열두시간보다_차이나면_감지시각()
    {
        // 공개 정보가 아직 이전 버전(며칠 전)을 가리키는 경우
        Assert.Null(Watcher.ChooseStoreDate(Detected, Unix(Detected.AddDays(-3)), 12));
        Assert.Null(Watcher.ChooseStoreDate(Detected, Unix(Detected.AddHours(-12.1)), 12));
    }

    [Fact]
    public void 공개시각이_없으면_감지시각() =>
        Assert.Null(Watcher.ChooseStoreDate(Detected, null, 12));
}

public class ReservationTests
{
    private static StoreEvent Ev(EventKind kind, string version, Platform p = Platform.GooglePlay, string app = "com.test.game", string name = "테스트게임", string? track = null) => new()
    {
        Kind = kind, Platform = p, AppKey = app, AppName = name, Version = version, Build = "77", Track = track,
        Date = new DateTime(2026, 12, 9, 10, 0, 0),
    };

    private static AppConfig Cfg(ReservationTrigger trigger, string? expected = null)
    {
        var cfg = new AppConfig();
        cfg.Templates = new()
        {
            new MessageTemplate { Id = "a", Name = "보고A", Body = "{앱목록}[{앱}]\n{플랫폼목록}{OS} {버전}({빌드}) {날짜}\n{/플랫폼목록}{/앱목록}* {메모}" },
            new MessageTemplate { Id = "b", Name = "보고B", Body = "{앱} 완료" },
        };
        cfg.Reservations.Add(new Reservation
        {
            TargetKeys = { "GooglePlay:com.test.game", "AppStore:com.test.game" },
            Memo = "신규 스테이지 추가",
            ExpectedVersion = expected,
            Trigger = trigger,
            TemplateIds = { "a", "b" },
        });
        return cfg;
    }

    [Fact]
    public void 공개되면_메모를_붙이고_모두_올라가면_여러_양식을_채운다()
    {
        var cfg = Cfg(ReservationTrigger.Published);
        var aos = Ev(EventKind.Updated, "1.2.0");
        Watcher.ApplyReservations(cfg, new() { aos });

        Assert.Equal("신규 스테이지 추가", aos.Memo);
        Assert.Empty(aos.Reports);                  // iOS 대기 중
        Assert.Contains("AppStore:com.test.game", aos.WaitingFor ?? "AppStore:com.test.game");
        Assert.False(cfg.Reservations[0].Done);

        var ios = Ev(EventKind.Updated, "1.2.0", Platform.AppStore);
        Watcher.ApplyReservations(cfg, new() { ios });
        Assert.True(cfg.Reservations[0].Done);
        Assert.Equal(2, ios.Reports.Count);
        Assert.Equal("[테스트게임]\nAOS 1.2.0(77) 2026-12-09\niOS 1.2.0(77) 2026-12-09\n* 신규 스테이지 추가\n", ios.Reports[0].Text);
        Assert.Equal("테스트게임 완료\n", ios.Reports[1].Text);
        Assert.Contains("보고문 2개 준비됨: 보고A, 보고B", Messages.Body(ios));
    }

    [Fact]
    public void 공개시_예약은_심사중에는_발동안함()
    {
        var cfg = Cfg(ReservationTrigger.Published);
        var e = Ev(EventKind.InReview, "1.2.0");
        Watcher.ApplyReservations(cfg, new() { e });
        Assert.Null(e.Memo);
    }

    [Fact]
    public void TestFlight_빌드에도_메모를_붙이고_예약은_정식출시까지_남는다()
    {
        var cfg = Cfg(ReservationTrigger.Published);
        var tf = Ev(EventKind.TestBuild, "1.2.0", Platform.AppStore, track: Watcher.TestFlightTrack);
        Watcher.ApplyReservations(cfg, new() { tf });
        Assert.Equal("신규 스테이지 추가", tf.Memo);
        Assert.Empty(cfg.Reservations[0].FiredKeys);
        Assert.Empty(cfg.Reservations[0].Hits);
    }

    [Fact]
    public void 내부테스트_업데이트에도_메모를_붙이고_정식출시때_완료된다()
    {
        var cfg = Cfg(ReservationTrigger.Published, "1.2.0");
        var internal1 = Ev(EventKind.Updated, "1.2.0", track: "internal");
        var internal2 = Ev(EventKind.Updated, "1.2.0", track: "internal");
        Watcher.ApplyReservations(cfg, new() { internal1 });
        Watcher.ApplyReservations(cfg, new() { internal2 });
        Assert.Equal("신규 스테이지 추가", internal1.Memo);
        Assert.Equal("신규 스테이지 추가", internal2.Memo); // 빌드를 다시 올려도 계속 붙음
        Assert.Empty(cfg.Reservations[0].FiredKeys);

        var aos = Ev(EventKind.Updated, "1.2.0", track: "production");
        var ios = Ev(EventKind.Updated, "1.2.0", Platform.AppStore);
        Watcher.ApplyReservations(cfg, new() { aos, ios });
        Assert.Equal("신규 스테이지 추가", aos.Memo);
        Assert.True(cfg.Reservations[0].Done);
        Assert.Equal(2, ios.Reports.Count);

        // 정식 출시 뒤에는 더 붙지 않음
        var later = Ev(EventKind.Updated, "1.2.0", track: "internal");
        Watcher.ApplyReservations(cfg, new() { later });
        Assert.Null(later.Memo);
    }

    [Fact]
    public void 모든변경_예약은_심사중에도_메모를_붙이고_공개때_기록()
    {
        var cfg = Cfg(ReservationTrigger.AnyChange);
        var review = Ev(EventKind.InReview, "1.2.0");
        Watcher.ApplyReservations(cfg, new() { review });
        Assert.Equal("신규 스테이지 추가", review.Memo);
        Assert.Empty(cfg.Reservations[0].FiredKeys);

        Watcher.ApplyReservations(cfg, new() { Ev(EventKind.Updated, "1.2.0") });
        Assert.Single(cfg.Reservations[0].Hits);
    }

    [Fact]
    public void 버전이_다르면_발동안함()
    {
        var cfg = Cfg(ReservationTrigger.Published, "v1.3.0");
        var e = Ev(EventKind.Updated, "1.2.0");
        Watcher.ApplyReservations(cfg, new() { e });
        Assert.Null(e.Memo);

        var ok = Ev(EventKind.Updated, "1.3.0");
        Watcher.ApplyReservations(cfg, new() { ok });
        Assert.NotNull(ok.Memo);
    }

    [Theory]
    [InlineData(null, "1.0.5", "30", true)]
    [InlineData("1.0.5", "1.0.5", "30", true)]
    [InlineData("1.0.5(30)", "1.0.5", "30", true)]
    [InlineData(" v1.0.5 ( 30 ) ", "1.0.5", "30", true)]
    [InlineData("1.0.5(30)", "1.0.5", "29", false)]
    [InlineData("1.0.5(30)", "1.0.4", "30", false)]
    [InlineData("1.0.5(30)", "1.0.5", null, true)] // 공개 페이지는 빌드를 알려주지 않음
    public void 예약_버전에_빌드까지_적을_수_있다(string? expected, string version, string? build, bool ok) =>
        Assert.Equal(ok, Watcher.MatchesVersion(expected, version, build));

    [Fact]
    public void 메모_없는_예약도_정식출시때_보고문을_채운다()
    {
        var cfg = Cfg(ReservationTrigger.Published, "1.2.0(77)");
        cfg.Reservations[0].Memo = "";
        cfg.Reservations[0].TargetKeys.Remove("AppStore:com.test.game");
        var e = Ev(EventKind.Updated, "1.2.0");
        Watcher.ApplyReservations(cfg, new() { e });
        Assert.Null(e.Memo);
        Assert.True(cfg.Reservations[0].Done);
        Assert.Equal(2, e.Reports.Count);
    }

    [Fact]
    public void 전체_복사에_제목_본문_메모_보고문이_모두_들어간다()
    {
        var cfg = Cfg(ReservationTrigger.Published);
        var aos = Ev(EventKind.Updated, "1.2.0");
        var ios = Ev(EventKind.Updated, "1.2.0", Platform.AppStore);
        Watcher.ApplyReservations(cfg, new() { aos });
        Watcher.ApplyReservations(cfg, new() { ios });

        var all = Messages.FullText(new[] { aos, ios });
        Assert.Contains("[업데이트] 테스트게임 · Google Play", all);
        Assert.Contains("[업데이트] 테스트게임 · App Store", all);
        Assert.Contains("📝 신규 스테이지 추가", all);
        Assert.Contains("⏳ 아직 대기", all);
        Assert.Contains("[보고A]\n[테스트게임]\nAOS 1.2.0(77) 2026-12-09", all);
        Assert.Contains("[보고B]\n테스트게임 완료", all);

        Assert.Equal("[테스트게임]\nAOS 1.2.0(77) 2026-12-09\niOS 1.2.0(77) 2026-12-09\n* 신규 스테이지 추가\n\n테스트게임 완료",
            Messages.ReportsText(new[] { aos, ios }));
    }

    [Fact]
    public void 알림_본문에_종류_플랫폼_날짜_버전_빌드가_있다()
    {
        var e = Ev(EventKind.Updated, "1.2.0");
        e.PreviousVersion = "1.1.0";
        e.DateFromStore = true;
        var body = Messages.Body(e);
        Assert.Contains("종류: 업데이트 (1.1.0 → 1.2.0)", body);
        Assert.Contains("플랫폼: Google Play", body);
        Assert.Contains("날짜: 2026-12-09 10:00", body);
        Assert.Contains("버전: 1.2.0", body);
        Assert.Contains("빌드: 77", body);
    }
}

/// <summary>회사 보고 형식 4가지가 그대로 나오는지</summary>
public class CompanyFormatTests
{
    private static readonly List<MessageTemplate> Tpl = MessageTemplate.Defaults();
    private static MessageTemplate T(string name) => Tpl.First(t => t.Name == name);

    private static Reservation Res(string memo, params (string app, Platform p, string ver, string build)[] hits)
    {
        var r = new Reservation { Memo = memo };
        foreach (var (app, p, ver, build) in hits)
        {
            var key = $"{p}:{app}";
            r.TargetKeys.Add(key);
            r.FiredKeys.Add(key);
            r.Hits.Add(new ReservationHit { TargetKey = key, AppName = app, Platform = p, Version = ver, Build = build, Date = new DateTime(2026, 12, 9) });
        }
        return r;
    }

    [Fact]
    public void 기본_형식()
    {
        var r = Res("버그 수정", ("앱A", Platform.GooglePlay, "1.0.1", "12"), ("앱A", Platform.AppStore, "1.0.1", "13"));
        Assert.Equal("""
            [앱A]
            AOS : 1.0.1 (12) / 2026-12-09
            iOS : 1.0.1 (13) / 2026-12-09

            * 버그 수정

            """, Messages.Fill(T("기본 형식"), r));
    }

    [Fact]
    public void 스토어별_변경사항_다름()
    {
        var r = Res("", ("앱A", Platform.AppStore, "1.0.1", "13"), ("앱A", Platform.GooglePlay, "1.0.1", "12"));
        r.PlatformMemos["GooglePlay"] = "변경사항1";
        r.PlatformMemos["AppStore"] = "변경사항2";
        Assert.Equal("""
            [앱A]
            AOS : 1.0.1 (12) / 2026-12-09

            * 변경사항1


            iOS : 1.0.1 (13) / 2026-12-09

            * 변경사항2

            """, Messages.Fill(T("스토어별 변경사항 다름"), r));
    }

    [Fact]
    public void 여러_앱_일괄()
    {
        var r = Res("공통 변경사항",
            ("앱1", Platform.GooglePlay, "2.0.0", "20"), ("앱1", Platform.AppStore, "2.0.0", "21"),
            ("앱2", Platform.GooglePlay, "3.0.0", "30"), ("앱2", Platform.AppStore, "3.0.0", "31"));
        Assert.Equal("""
            * 공통 변경사항

            [앱1]
            AOS : 2.0.0 (20) / 2026-12-09
            iOS : 2.0.0 (21) / 2026-12-09
            [앱2]
            AOS : 3.0.0 (30) / 2026-12-09
            iOS : 3.0.0 (31) / 2026-12-09

            """, Messages.Fill(T("여러 앱 일괄"), r));
    }

    [Fact]
    public void 여러_앱_일괄_한쪽_스토어만()
    {
        var r = Res("ATT 정책 대응 일괄 업데이트(iOS)",
            ("앱1", Platform.AppStore, "2.0.1", "22"), ("앱2", Platform.AppStore, "3.0.1", "32"), ("앱3", Platform.AppStore, "1.1.0", "5"));
        Assert.Equal("""
            * ATT 정책 대응 일괄 업데이트(iOS)

            [앱1]
            iOS : 2.0.1 (22) / 2026-12-09
            [앱2]
            iOS : 3.0.1 (32) / 2026-12-09
            [앱3]
            iOS : 1.1.0 (5) / 2026-12-09

            """, Messages.Fill(T("여러 앱 일괄"), r));
    }
}

public class AuthTests
{
    private static byte[] B64UrlDecode(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    [Fact]
    public void Google_서비스계정_JWT_서명이_검증된다()
    {
        using var rsa = RSA.Create(2048);
        var json = JsonSerializer.Serialize(new
        {
            type = "service_account",
            client_email = "bot@proj.iam.gserviceaccount.com",
            private_key = rsa.ExportPkcs8PrivateKeyPem(),
            token_uri = "https://oauth2.googleapis.com/token",
        });
        var jwt = new GooglePlayApi(json).CreateAssertion(DateTimeOffset.UtcNow).Split('.');

        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), B64UrlDecode(jwt[2]),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var payload = JsonDocument.Parse(B64UrlDecode(jwt[1])).RootElement;
        Assert.Equal("bot@proj.iam.gserviceaccount.com", payload.GetProperty("iss").GetString());
        Assert.Contains("androidpublisher", payload.GetProperty("scope").GetString());
    }

    [Fact]
    public void AppStoreConnect_ES256_토큰_서명이_검증된다()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var jwt = new AppStoreConnectApi("issuer-1", "KEY123", ec.ExportPkcs8PrivateKeyPem()).CreateToken(DateTimeOffset.UtcNow).Split('.');

        var sig = B64UrlDecode(jwt[2]);
        Assert.Equal(64, sig.Length); // r||s
        Assert.True(ec.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), sig, HashAlgorithmName.SHA256));
        var header = JsonDocument.Parse(B64UrlDecode(jwt[0])).RootElement;
        Assert.Equal("KEY123", header.GetProperty("kid").GetString());
        var payload = JsonDocument.Parse(B64UrlDecode(jwt[1])).RootElement;
        Assert.Equal("appstoreconnect-v1", payload.GetProperty("aud").GetString());
        Assert.True(payload.GetProperty("exp").GetInt64() - payload.GetProperty("iat").GetInt64() <= 1200);
    }
}

public class SetupHelpTests
{
    [Theory]
    [InlineData("https://hooks.slack.com/services/T000/B000/XXXX", true)]
    [InlineData("  https://hooks.slack.com/services/T000/B000/XXXX  ", true)]
    [InlineData("http://hooks.slack.com/services/T000/B000/XXXX", false)]
    [InlineData("https://hooks.slack.com/services/T000/B000", false)]
    [InlineData("https://hooks.slack.com/triggers/T000/123/abc", false)]
    [InlineData("https://example.com/services/T000/B000/XXXX", false)]
    [InlineData("", false)]
    public void 슬랙_웹훅_주소_모양(string url, bool ok) => Assert.Equal(ok, SetupHelp.IsSlackWebhook(url));

    [Fact]
    public void 슬랙_오류를_할일로_설명()
    {
        var gone = new HttpRequestException("Slack 전송 실패 (404): no_service", null, System.Net.HttpStatusCode.NotFound);
        Assert.Contains("웹훅을 새로 만들어야", SetupHelp.ExplainSlack(gone));
        var archived = new HttpRequestException("Slack 전송 실패 (410): channel_is_archived", null, System.Net.HttpStatusCode.Gone);
        Assert.Contains("보관", SetupHelp.ExplainSlack(archived));
    }

    [Theory]
    [InlineData("storewatcher", true)]
    [InlineData("store-watcher-01", true)]
    [InlineData("sw", false)]               // 너무 짧음
    [InlineData("StoreWatcher", false)]     // 대문자
    [InlineData("1storewatcher", false)]    // 숫자로 시작
    [InlineData("storewatcher-", false)]    // 하이픈으로 끝남
    [InlineData("store_watcher", false)]    // 밑줄
    public void 서비스_계정_ID_규칙(string id, bool ok) =>
        Assert.Equal(ok, SetupHelp.IsValidServiceAccountId(id));

    [Theory]
    [InlineData("AuthKey_2X9R4HXF34.p8", "2X9R4HXF34")]
    [InlineData("AuthKey_2X9R4HXF34 (1).p8", "2X9R4HXF34")] // 같은 파일을 두 번 받은 경우
    [InlineData("/Users/me/Downloads/AuthKey_ABCDE12345.p8", "ABCDE12345")]
    [InlineData("mykey.p8", null)]
    public void p8_파일명에서_KeyID를_뽑는다(string file, string? expected) =>
        Assert.Equal(expected, SetupHelp.KeyIdFromFileName(file));

    [Fact]
    public void Apple_ID_형식_검사()
    {
        Assert.True(SetupHelp.IsValidIssuerId("57246542-96fe-1a63-e053-0824d011072a"));
        Assert.False(SetupHelp.IsValidIssuerId("57246542"));
        Assert.True(SetupHelp.IsValidKeyId("2X9R4HXF34"));
        Assert.False(SetupHelp.IsValidKeyId("2x9r4hxf3"));
    }

    [Fact]
    public void 연결_오류를_할_일로_설명한다()
    {
        static HttpRequestException Err(int code, string body) =>
            new($"요청 실패 ({code}): {body}", null, (System.Net.HttpStatusCode)code);

        Assert.Contains("API가 아직 꺼져", SetupHelp.Explain(Platform.GooglePlay,
            Err(403, """{"error":{"status":"PERMISSION_DENIED","details":[{"reason":"SERVICE_DISABLED"}]}}""")));
        Assert.Contains("Play Console", SetupHelp.Explain(Platform.GooglePlay,
            Err(403, """{"error":{"message":"The caller does not have permission","status":"PERMISSION_DENIED"}}""")));
        Assert.Contains("새 키", SetupHelp.Explain(Platform.GooglePlay, Err(400, """{"error":"invalid_grant"}""")));
        Assert.Contains("서로 맞지 않아요", SetupHelp.Explain(Platform.AppStore, Err(401, "NOT_AUTHORIZED")));
        Assert.Contains("앱 관리", SetupHelp.Explain(Platform.AppStore, Err(403, "FORBIDDEN")));
        Assert.Contains("인터넷", SetupHelp.Explain(Platform.AppStore, new HttpRequestException("No such host")));
        Assert.Null(SetupHelp.Explain(Platform.AppStore, Err(500, "boom")));
    }

    [Fact]
    public void 관리자_부탁_문구에_서비스_계정_이메일이_들어간다() =>
        Assert.Contains("bot@proj.iam.gserviceaccount.com", SetupHelp.GooglePlayInviteRequest("bot@proj.iam.gserviceaccount.com"));
}

public class TeamConfigTests
{
    private static AppConfig Sample()
    {
        var g = new Account { Platform = Platform.GooglePlay, DisplayName = "회사 Google", ServiceAccountEmail = "bot@p.iam.gserviceaccount.com", Tracks = { "internal" } };
        var a = new Account { Platform = Platform.AppStore, DisplayName = "회사 Apple", IssuerId = "57246542-96fe-1a63-e053-0824d011072a", KeyId = "2X9R4HXF34", WatchTestFlight = true };
        var cfg = new AppConfig { SlackWebhookUrl = "https://hooks.slack.com/secret" };
        cfg.Accounts.AddRange(new[] { g, a });
        cfg.Targets.Add(new WatchTarget { Platform = Platform.GooglePlay, AppKey = "com.example.a", Name = "A", AccountId = g.Id });
        cfg.Targets.Add(new WatchTarget { Platform = Platform.GooglePlay, AppKey = "com.example.off", Name = "꺼둔 앱", AccountId = g.Id, Enabled = false });
        cfg.Targets.Add(new WatchTarget { Platform = Platform.AppStore, AppKey = "com.example.a", Name = "A", AccountId = a.Id, AppleAppId = "123" });
        cfg.Targets.Add(new WatchTarget { Platform = Platform.AppStore, AppKey = "com.other", Name = "공개", AccountId = null });
        cfg.Templates.Add(new MessageTemplate { Name = "팀 보고", Body = "{앱} {버전}" });
        return cfg;
    }

    [Fact]
    public void 저장했다가_읽으면_계정_키_앱_양식이_그대로다()
    {
        var src = Sample();
        var secrets = new Dictionary<string, string> { [src.Accounts[0].Id] = "{json}", [src.Accounts[1].Id] = "-----BEGIN PRIVATE KEY-----" };
        var bundle = TeamConfig.Create(src, id => secrets.GetValueOrDefault(id), out var missing);
        Assert.Empty(missing);

        var file = TeamConfig.Serialize(bundle);
        Assert.DoesNotContain("hooks.slack.com", file); // 개인 설정은 담지 않음

        var back = TeamConfig.Parse(file);
        Assert.Equal(2, back.Accounts.Count);
        Assert.Equal("-----BEGIN PRIVATE KEY-----", back.Accounts[1].Secret);
        Assert.True(back.Accounts[1].Account.WatchTestFlight);
        Assert.Equal(4, back.Targets.Count);
        Assert.All(back.Targets, t => Assert.False(t.Enabled)); // 내 체크 상태와 상관없이 모두 꺼진 채로 (팀원이 각자 고름)
        Assert.Contains(back.Templates, t => t.Name == "팀 보고");
    }

    [Theory]
    [InlineData("{\"hello\":1}")]
    [InlineData("not json")]
    [InlineData("{\"format\":\"storewatcher-team\"}")]
    public void 다른_파일이면_알아보기_쉬운_오류(string text) =>
        Assert.Contains("팀 설정 파일이 아니에요", Assert.Throws<InvalidDataException>(() => TeamConfig.Parse(text)).Message);

    [Fact]
    public void 키를_못_읽는_계정은_빠지고_그_계정_앱도_빠진다()
    {
        var src = Sample();
        var bundle = TeamConfig.Create(src, id => id == src.Accounts[1].Id ? "p8" : null, out var missing);
        Assert.Equal(new[] { "회사 Google" }, missing);
        Assert.Single(bundle.Accounts);
        Assert.DoesNotContain(bundle.Targets, t => t.Platform == Platform.GooglePlay);
        Assert.Contains(bundle.Targets, t => t.AccountId == null); // 공개 스토어 앱은 포함
    }

    [Fact]
    public void 가져오기는_새_계정을_추가하고_기존_앱_설정은_건드리지_않는다()
    {
        var src = Sample();
        var bundle = TeamConfig.Create(src, id => "secret-" + id, out _);

        // 이미 같은 Apple 키와 A 앱(내가 꺼 둔)을 가진 팀원
        var mine = new AppConfig();
        var myApple = new Account { Platform = Platform.AppStore, DisplayName = "내 Apple", IssuerId = src.Accounts[1].IssuerId, KeyId = src.Accounts[1].KeyId };
        mine.Accounts.Add(myApple);
        mine.Targets.Add(new WatchTarget { Platform = Platform.AppStore, AppKey = "com.example.a", Name = "A", AccountId = myApple.Id, Enabled = false });

        var stored = new Dictionary<string, string>();
        var r = TeamConfig.Merge(mine, bundle, (id, s) => stored[id] = s);

        Assert.Equal(1, r.AccountsAdded);    // Google 새로 추가
        Assert.Equal(1, r.AccountsUpdated);  // Apple 은 같은 키 → 키만 갱신
        Assert.Equal(2, mine.Accounts.Count);
        Assert.Equal(3, r.TargetsAdded);     // Google 2개 + 공개 1개 (iOS A 는 이미 있음)
        Assert.False(mine.Targets.Single(t => t.Platform == Platform.AppStore && t.AppKey == "com.example.a").Enabled); // 내가 끈 건 그대로
        Assert.All(mine.Targets.Where(t => t.Platform == Platform.GooglePlay), t => Assert.False(t.Enabled)); // 새로 받은 앱은 꺼진 채로

        var newGoogle = mine.Accounts.Single(a => a.Platform == Platform.GooglePlay);
        Assert.NotEqual(src.Accounts[0].Id, newGoogle.Id);                   // 새 Id 발급
        Assert.True(stored.ContainsKey(newGoogle.Id) && stored.ContainsKey(myApple.Id));
        Assert.All(mine.Targets.Where(t => t.Platform == Platform.GooglePlay), t => Assert.Equal(newGoogle.Id, t.AccountId));

        // 두 번 가져와도 중복되지 않음
        var again = TeamConfig.Merge(mine, bundle, (_, _) => { });
        Assert.Equal(0, again.AccountsAdded);
        Assert.Equal(0, again.TargetsAdded);
        Assert.Equal(0, again.TemplatesAdded);
    }
}

public class StatusOrderTests
{
    [Fact]
    public void 기본은_최근_업데이트순이고_날짜_모르는_앱은_뒤로()
    {
        var cfg = new AppConfig();
        cfg.Targets.Add(new WatchTarget { Platform = Platform.GooglePlay, AppKey = "a", Name = "가나다" });
        cfg.Targets.Add(new WatchTarget { Platform = Platform.AppStore, AppKey = "b", Name = "Zoo" });
        cfg.Targets.Add(new WatchTarget { Platform = Platform.GooglePlay, AppKey = "b", Name = "Zoo" });
        cfg.Targets.Add(new WatchTarget { Platform = Platform.GooglePlay, AppKey = "c", Name = "모름" });
        cfg.Targets.Add(new WatchTarget { Platform = Platform.GooglePlay, AppKey = "d", Name = "꺼짐", Enabled = false });

        var state = new AppState();
        state.Snapshots[Watcher.SnapshotKey(cfg.Targets[0], null)] = new Snapshot { Found = true, StoreDate = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() };
        state.Snapshots[Watcher.SnapshotKey(cfg.Targets[1], null)] = new Snapshot { Found = true, StoreDate = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() };
        // Zoo 의 Android 는 기록에만 더 최근 업데이트가 있음
        state.History.Add(new StoreEvent { Platform = Platform.GooglePlay, AppKey = "b", Date = new DateTime(2026, 12, 5) });

        // 같은 게임(Zoo)도 AOS·iOS 를 따로, 각자 날짜로 정렬
        string Id((WatchTarget Target, DateTime? LastUpdate) e) => $"{Messages.PlatformTag(e.Target.Platform)}-{e.Target.Name}";
        var recent = StatusOrder.Entries(cfg, state, StatusSortMode.Recent);
        Assert.Equal(new[] { "AOS-Zoo", "AOS-가나다", "iOS-Zoo", "AOS-모름" }, recent.Select(Id));
        Assert.Equal(new DateTime(2026, 12, 5), recent[0].LastUpdate);
        Assert.Equal(new DateTime(2026, 10, 1), recent[2].LastUpdate!.Value.Date);
        Assert.Null(recent[3].LastUpdate);

        var byName = StatusOrder.Entries(cfg, state, StatusSortMode.Name);
        var names = new[] { "Zoo", "가나다", "모름" }.OrderBy(n => n, StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture, true)).ToList();
        Assert.Equal(names, byName.Select(e => e.Target.Name).Distinct());
        Assert.Equal(new[] { "AOS-Zoo", "iOS-Zoo" }, byName.Where(e => e.Target.Name == "Zoo").Select(Id)); // 이름이 같으면 AOS 다음 iOS
        Assert.DoesNotContain(byName, e => e.Target.Name == "꺼짐");
    }

    [Fact]
    public void 새_설정의_기본_정렬은_최근_업데이트순() =>
        Assert.Equal(StatusSortMode.Recent, new AppConfig().StatusSort);
}

public class CatSkinTests
{
    [Fact]
    public void 모르는_스킨이나_그림_없는_폴더는_기본_치즈()
    {
        Assert.Equal("cheese", CatSkins.Resolve(new AppConfig()));
        Assert.Equal("tuxedo", CatSkins.Resolve(new AppConfig { CatSkin = "tuxedo" }));
        Assert.Equal("cheese", CatSkins.Resolve(new AppConfig { CatSkin = "없는스킨" }));
        Assert.Equal("cheese", CatSkins.Resolve(new AppConfig { CatSkin = CatSkins.Custom, CatSkinFolder = "/없는/폴더" }));
    }

    [Fact]
    public void 내_그림_폴더는_없는_그림을_비슷한_그림으로_대신한다()
    {
        var dir = Directory.CreateTempSubdirectory("swskin").FullName;
        try
        {
            Assert.False(CatSkins.IsUsableFolder(dir));
            File.WriteAllBytes(Path.Combine(dir, "idle_0.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(dir, "sleep_0.png"), new byte[] { 1 });
            Assert.True(CatSkins.IsUsableFolder(dir));
            Assert.Equal(CatSkins.Custom, CatSkins.Resolve(new AppConfig { CatSkin = CatSkins.Custom, CatSkinFolder = dir }));

            Assert.EndsWith("sleep_0.png", CatSkins.CustomFile(dir, "sleep_1"));
            Assert.EndsWith("idle_0.png", CatSkins.CustomFile(dir, "alert_1"));
            Assert.EndsWith("idle_0.png", CatSkins.CustomFile(dir, "blink"));
            Assert.Equal(7, CatSkins.MissingFrames(dir).Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 기본_스킨_그림이_모두_들어_있다()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !Directory.Exists(Path.Combine(root, "src", "StoreWatcher"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        foreach (var (id, _) in CatSkins.BuiltIn)
            foreach (var f in CatSkins.Frames)
                Assert.True(File.Exists(Path.Combine(root!, "src", "StoreWatcher", "Assets", "Cat", id, f + ".png")), $"{id}/{f}.png 없음");
    }

    [Fact]
    public void 걸어_다니는_줄무늬_고양이는_걷기_그림_4장이_있다()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !Directory.Exists(Path.Combine(root, "src", "StoreWatcher"))) root = Path.GetDirectoryName(root);
        foreach (var f in CatSkins.WalkFrames)
            Assert.True(File.Exists(Path.Combine(root!, "src", "StoreWatcher", "Assets", "Cat", "tabby", f + ".png")), $"tabby/{f}.png 없음");
        Assert.True(CatSkins.IsBuiltIn("tabby"));
    }

    [Fact]
    public void 기본_스킨_그림은_모두_136x96_이다()
    {
        // 창의 그림 칸이 136x96 이라 크기가 다르면 늘어나서 도트가 고르지 않게 보임
        var root = AppContext.BaseDirectory;
        while (root != null && !Directory.Exists(Path.Combine(root, "src", "StoreWatcher"))) root = Path.GetDirectoryName(root);
        var dir = Path.Combine(root!, "src", "StoreWatcher", "Assets", "Cat");
        foreach (var path in Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories))
        {
            var b = File.ReadAllBytes(path);
            // PNG IHDR: 16바이트부터 폭, 20바이트부터 높이 (빅엔디언)
            int w = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
            int h = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
            Assert.True(w == 136 && h == 96, $"{Path.GetRelativePath(dir, path)} 크기 {w}x{h}");
        }
    }
}

public class QuotaTests
{
    [Fact]
    public void 한도_초과_응답을_알아본다()
    {
        Assert.True(Http.IsQuota(System.Net.HttpStatusCode.Forbidden,
            "{\"error\":{\"code\":403,\"message\":\"Listing releases quota exceeded.\",\"status\":\"PERMISSION_DENIED\"}}"));
        Assert.True(Http.IsQuota(System.Net.HttpStatusCode.TooManyRequests, ""));
        Assert.False(Http.IsQuota(System.Net.HttpStatusCode.Forbidden,
            "{\"error\":{\"code\":403,\"message\":\"The caller does not have permission\",\"status\":\"PERMISSION_DENIED\"}}"));
    }

    [Fact]
    public void 한도_초과는_권한_문제로_설명하지_않는다()
    {
        var ex = new QuotaExceededException("Google Play 릴리스 조회(production)", System.Net.HttpStatusCode.Forbidden);
        Assert.Contains("한도", SetupHelp.Explain(Platform.GooglePlay, ex));
        Assert.DoesNotContain("권한", SetupHelp.Explain(Platform.GooglePlay, ex));
    }
}

public class LaunchAtLoginTests
{
    [Fact]
    public void Mac_앱_번들이면_open_으로_띄우고_번들_경로를_기억한다()
    {
        var exe = "/Users/me/My Apps/StoreWatcher.app/Contents/MacOS/StoreWatcher";
        Assert.Equal("/Users/me/My Apps/StoreWatcher.app", OsIntegration.AppBundleOf(exe));
        var xml = OsIntegration.MacAgentXml(exe);
        Assert.Contains("<string>/usr/bin/open</string>", xml);
        Assert.Contains("<string>--background</string>", xml);
        Assert.Equal("/Users/me/My Apps/StoreWatcher.app", OsIntegration.RegisteredTarget(xml));
        // plist 는 첫 글자부터 <?xml 이어야 하고, XML 로 읽혀야 함
        Assert.StartsWith("<?xml", xml);
        var doc = System.Xml.Linq.XDocument.Parse(xml);
        var args = doc.Descendants("array").Single().Elements("string").Select(e => e.Value).ToList();
        Assert.Equal(new[] { "/usr/bin/open", "-g", "/Users/me/My Apps/StoreWatcher.app", "--args", "--background" }, args);
    }

    [Fact]
    public void 번들이_아니면_실행_파일을_바로_띄운다()
    {
        var xml = OsIntegration.MacAgentXml("/opt/sw/StoreWatcher");
        Assert.DoesNotContain("/usr/bin/open", xml);
        Assert.Equal("/opt/sw/StoreWatcher", OsIntegration.RegisteredTarget(xml));
    }

    [Fact]
    public void Windows_등록_값에서_경로를_읽는다()
    {
        Assert.Equal(@"C:\Tools\StoreWatcher\StoreWatcher.exe",
            OsIntegration.RegisteredTarget("\"C:\\Tools\\StoreWatcher\\StoreWatcher.exe\" --background"));
    }
}

public class PlatformTagTests
{
    [Fact]
    public void 앱스토어는_iOS_구글플레이는_AOS()
    {
        Assert.Equal("iOS", Messages.PlatformTag(Platform.AppStore));
        Assert.Equal("AOS", Messages.PlatformTag(Platform.GooglePlay));
    }
}

public class RowLastUpdateTests
{
    [Fact]
    public void iOS_와_AOS_날짜를_따로_계산하고_앱_날짜는_둘_중_최근()
    {
        var ios = new WatchTarget { Platform = Platform.AppStore, AppKey = "1", Name = "앱" };
        var aos = new WatchTarget { Platform = Platform.GooglePlay, AppKey = "com.a", Name = "앱" };
        var state = new AppState();
        state.Snapshots[ios.Key] = new Snapshot { Found = true, StoreDate = new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() };
        state.History.Add(new StoreEvent { Platform = Platform.GooglePlay, AppKey = "com.a", Track = "production", Date = new DateTime(2026, 12, 10) });
        state.History.Add(new StoreEvent { Platform = Platform.GooglePlay, AppKey = "com.a", Track = "internal", Date = new DateTime(2026, 12, 12) });

        Assert.Equal(new DateTime(2026, 12, 1), StatusOrder.LastUpdate(ios, null, state)!.Value.Date);
        Assert.Equal(new DateTime(2026, 12, 10), StatusOrder.LastUpdate(aos, null, state));        // 공개 트랙
        Assert.Equal(new DateTime(2026, 12, 12), StatusOrder.LastUpdate(aos, "internal", state));  // 내부 트랙은 따로
        var cfg = new AppConfig { Targets = { ios, aos } };
        Assert.Equal(new DateTime(2026, 12, 10), StatusOrder.LastUpdate(new[] { ios, aos }, cfg, state));
    }
}

public class PublicDateTests
{
    [Fact]
    public void 공개_페이지_버전이_같거나_숫자가_없으면_날짜가_최신()
    {
        Assert.True(Watcher.PublicDateMatches("1.0.11", "1.0.11"));
        Assert.True(Watcher.PublicDateMatches("기기에 따라 다름", "1.0.11"));
        Assert.False(Watcher.PublicDateMatches("1.0.10", "1.0.11")); // 공개 페이지가 아직 이전 버전 → 다시 조회
    }

    [Fact]
    public void 계정_앱은_날짜만_바뀐_것을_업데이트로_보지_않는다()
    {
        var t = new WatchTarget { Platform = Platform.GooglePlay, AppKey = "com.a", Name = "A" };
        var prev = new Snapshot { Found = true, Live = new ReleaseInfo { Version = "1.0", State = ReleaseState.Live }, StoreDate = 100, StoreDateVersion = "0.9" };
        var cur = new Snapshot { Found = true, Live = new ReleaseInfo { Version = "1.0", State = ReleaseState.Live }, StoreDate = 200, StoreDateVersion = "1.0" };
        Assert.Empty(ChangeDetector.Compare(t, prev, cur, "production", true));
    }
}

public class QuotaSavingTests
{
    [Fact]
    public void 방금_확인했으면_켤_때_다시_확인하지_않는다()
    {
        var now = new DateTime(2026, 12, 14, 12, 0, 0);
        Assert.True(Watcher.ShouldCheckOnLaunch(null, now));
        Assert.False(Watcher.ShouldCheckOnLaunch(now.AddMinutes(-5), now));
        Assert.True(Watcher.ShouldCheckOnLaunch(now.AddMinutes(-20), now));
        Assert.True(Watcher.ShouldCheckOnLaunch(now.AddHours(1), now)); // 시계가 바뀐 경우
    }

    [Fact]
    public void 공개_줄을_테스트_트랙보다_먼저_확인한다()
    {
        var t = new WatchTarget { Platform = Platform.GooglePlay, AppKey = "a", Name = "A" };
        var order = Watcher.OrderForCheck(new (WatchTarget, Account?, string?)[] { (t, null, "internal"), (t, null, "production"), (t, null, Watcher.TestFlightTrack), (t, null, null) });
        Assert.Equal(new string?[] { "production", null, "internal", Watcher.TestFlightTrack }, order.Select(o => o.Track));
    }

    [Fact]
    public void 공개_페이지_대신_값의_날짜도_최근_업데이트에_쓴다()
    {
        var t = new WatchTarget { Platform = Platform.GooglePlay, AppKey = "a", Name = "A" };
        var state = new AppState();
        var key = Watcher.SnapshotKey(t, "production");
        state.Snapshots[key] = new Snapshot { Found = true, Live = new ReleaseInfo { Version = "1.0", Build = "1" } };
        state.PublicInfo[key] = new Snapshot { Found = true, Live = new ReleaseInfo { Version = "1.1" }, StoreDate = new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() };
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero).LocalDateTime, StatusOrder.LastUpdate(t, "production", state));
    }
}

public class VersionCompareTests
{
    [Fact]
    public void 버전을_숫자로_비교한다()
    {
        Assert.True(Watcher.CompareVersions("1.0.10", "1.0.9") > 0);
        Assert.True(Watcher.CompareVersions("1.0.18", "1.0.19") < 0);
        Assert.Equal(0, Watcher.CompareVersions("1.0", "1.0.0"));
        Assert.Null(Watcher.CompareVersions("기기에 따라 다름", "1.0"));
    }

    [Fact]
    public void 기록보다_오래된_공개_페이지_날짜는_쓰지_않는다()
    {
        var t = new WatchTarget { Platform = Platform.GooglePlay, AppKey = "a", Name = "A" };
        var state = new AppState();
        var key = Watcher.SnapshotKey(t, "production");
        state.Snapshots[key] = new Snapshot { Found = true, Live = new ReleaseInfo { Version = "1.0.19", Build = "35" } };
        state.PublicInfo[key] = new Snapshot { Found = true, Live = new ReleaseInfo { Version = "1.0.18" }, StoreDate = 1764720000 };
        Assert.Null(StatusOrder.LastUpdate(t, "production", state));
    }
}
