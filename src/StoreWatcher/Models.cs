namespace StoreWatcher;

public enum Platform { GooglePlay, AppStore }

public enum StatusSortMode { Recent, Name }

/// <summary>개발자 계정 연결 정보. 키(비밀)는 SecretStore 에 따로 저장.</summary>
public sealed class Account
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public Platform Platform { get; set; }
    public string DisplayName { get; set; } = "";

    // Google Play: 서비스 계정 이메일 (표시용)
    public string? ServiceAccountEmail { get; set; }

    // App Store Connect API 키
    public string? IssuerId { get; set; }
    public string? KeyId { get; set; }

    /// <summary>Google Play 감시 트랙 (production, beta, alpha, internal …)</summary>
    public List<string> Tracks { get; set; } = new() { "production" };

    /// <summary>App Store Connect: TestFlight 빌드(업로드·베타 심사)도 확인</summary>
    public bool WatchTestFlight { get; set; }
}

/// <summary>감시 대상 앱 (플랫폼별 1개)</summary>
public sealed class WatchTarget
{
    public Platform Platform { get; set; }
    /// <summary>Android 패키지명 또는 iOS 번들 ID</summary>
    public string AppKey { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>null 이면 계정 없이 공개 스토어 정보만 확인</summary>
    public string? AccountId { get; set; }
    /// <summary>App Store Connect 앱 ID (계정 모드)</summary>
    public string? AppleAppId { get; set; }
    public bool Enabled { get; set; } = true;

    public string Key => $"{Platform}:{AppKey}";
}

/// <summary>"이 앱이 올라가면 이 메모와 함께 알려줘" 예약</summary>
public sealed class Reservation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>대상 WatchTarget.Key 목록 (예: Android + iOS 동시 대기)</summary>
    public List<string> TargetKeys { get; set; } = new();
    public string TargetName { get; set; } = "";
    /// <summary>이미 알림이 나간 대상</summary>
    public List<string> FiredKeys { get; set; } = new();
    /// <summary>비우면 다음 변경에 적용</summary>
    public string? ExpectedVersion { get; set; }
    public ReservationTrigger Trigger { get; set; } = ReservationTrigger.Published;
    /// <summary>공통 변경사항 메모</summary>
    public string Memo { get; set; } = "";
    /// <summary>스토어별로 내용이 다를 때 (key: "GooglePlay" / "AppStore")</summary>
    public Dictionary<string, string> PlatformMemos { get; set; } = new();
    /// <summary>공개된 대상별 결과 (보고문 생성용)</summary>
    public List<ReservationHit> Hits { get; set; } = new();
    /// <summary>모든 대상이 공개되면 채워지는 보고문</summary>
    public List<FilledReport> Reports { get; set; } = new();

    public string? PlatformMemo(Platform p) =>
        PlatformMemos.TryGetValue(p.ToString(), out var m) && !string.IsNullOrWhiteSpace(m) ? m.Trim() : null;
    /// <summary>알림 시 자동으로 채울 보고 양식들 (MessageTemplate.Id)</summary>
    public List<string> TemplateIds { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    /// <summary>마지막으로 알림이 나간 시각</summary>
    public DateTime? FiredAt { get; set; }
    public List<string> FiredLog { get; set; } = new();

    public bool Done => TargetKeys.Count > 0 && TargetKeys.All(FiredKeys.Contains);
}

public sealed class ReservationHit
{
    public string TargetKey { get; set; } = "";
    public string AppName { get; set; } = "";
    public Platform Platform { get; set; }
    public string? Version { get; set; }
    public string? Build { get; set; }
    public DateTime Date { get; set; }
}

public enum ReservationTrigger
{
    /// <summary>스토어에 공개(등록/업데이트)됐을 때</summary>
    Published,
    /// <summary>심사 상태 변경 포함 모든 변경</summary>
    AnyChange,
}

public sealed class AppConfig
{
    public string Country { get; set; } = "kr";
    public string Lang { get; set; } = "ko";
    public bool DailyCheck { get; set; } = true;
    /// <summary>0 이면 끔. 켜져 있는 동안 N시간마다 확인.</summary>
    public int IntervalHours { get; set; } = 0;
    public bool AlwaysOnTop { get; set; }
    public bool NotifyReviewChanges { get; set; } = true;
    /// <summary>공개 스토어 업데이트 시각이 감지 시각과 이 시간 이내로 차이 나면 공개 시각을 날짜로 사용</summary>
    public double StoreDateToleranceHours { get; set; } = 12;
    public string? SlackWebhookUrl { get; set; }
    /// <summary>화면 고양이 위치 (고양이 발밑 가운데, 화면 좌표). 없으면 주 화면 오른쪽 아래.</summary>
    public int? CatX { get; set; }
    public int? CatY { get; set; }
    /// <summary>고양이 스킨 id (CatSkins.BuiltIn 또는 "custom")</summary>
    public string CatSkin { get; set; } = "cheese";
    /// <summary>스킨이 "custom" 일 때 쓸 내 그림 폴더 (idle_0.png 등)</summary>
    public string? CatSkinFolder { get; set; }
    /// <summary>현황 탭 앱 정렬 (기본: 최근 업데이트순)</summary>
    public StatusSortMode StatusSort { get; set; } = StatusSortMode.Recent;
    /// <summary>이미 가져온 팀 설정 파일(해시). 같은 파일은 다시 가져오지 않음</summary>
    public string? ImportedTeamFile { get; set; }

    public List<Account> Accounts { get; set; } = new();
    public List<WatchTarget> Targets { get; set; } = new();
    public List<Reservation> Reservations { get; set; } = new();
    public List<MessageTemplate> Templates { get; set; } = MessageTemplate.Defaults();
}

/// <summary>
/// 회사 보고 등에 쓰는 메시지 양식. 문법은 Messages.Render 참고.
/// </summary>
public sealed class MessageTemplate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";

    public const string Help =
        "반복: {앱목록} … {/앱목록} (앱마다), {플랫폼목록} … {/플랫폼목록} (스토어마다)\n" +
        "값: {앱} {OS}(AOS/iOS) {플랫폼} {버전} {빌드} {날짜}(yyyy-MM-dd) {일시} {메모}(공통) {플랫폼메모}(스토어별, 없으면 공통) " +
        "{종류} {이전버전} {트랙} {링크} {오늘}";

    public static List<MessageTemplate> Defaults() => new()
    {
        new MessageTemplate
        {
            Name = "기본 형식",
            Body = """
                {앱목록}[{앱}]
                {플랫폼목록}{OS} : {버전} ({빌드}) / {날짜}
                {/플랫폼목록}{/앱목록}
                * {메모}
                """,
        },
        new MessageTemplate
        {
            Name = "스토어별 변경사항 다름",
            Body = """
                {앱목록}[{앱}]
                {플랫폼목록}{OS} : {버전} ({빌드}) / {날짜}

                * {플랫폼메모}


                {/플랫폼목록}{/앱목록}
                """,
        },
        new MessageTemplate
        {
            Name = "여러 앱 일괄",
            Body = """
                * {메모}

                {앱목록}[{앱}]
                {플랫폼목록}{OS} : {버전} ({빌드}) / {날짜}
                {/플랫폼목록}{/앱목록}
                """,
        },
    };
}

/// <summary>정규화된 릴리스 상태</summary>
public enum ReleaseState
{
    Unknown,
    Draft,          // 작성 중 / 제출 준비
    InReview,       // 심사 대기·심사 중
    Approved,       // 승인됨, 개발자 출시 대기
    Rejected,       // 거절
    Live,           // 스토어 공개
}

public sealed class ReleaseInfo
{
    public string? Version { get; set; }
    public string? Build { get; set; }
    public ReleaseState State { get; set; }
    public string? RawState { get; set; }
    public string? Track { get; set; }
    /// <summary>롤아웃 비율 등 부가 정보</summary>
    public string? Detail { get; set; }

    public bool SameAs(ReleaseInfo? o) =>
        o != null && o.Version == Version && o.Build == Build && o.State == State;
}

/// <summary>한 시점의 앱 상태</summary>
public sealed class Snapshot
{
    public bool Found { get; set; }
    public string? Title { get; set; }
    /// <summary>현재 스토어에 공개된 릴리스</summary>
    public ReleaseInfo? Live { get; set; }
    /// <summary>진행 중인 다음 릴리스 (심사 중/승인 대기/거절 등)</summary>
    public ReleaseInfo? Pending { get; set; }
    /// <summary>스토어 기준 공개 시각 (unix seconds, 알 수 있을 때만)</summary>
    public long? StoreDate { get; set; }
    /// <summary>
    /// 개발자 계정으로 확인하는 앱: StoreDate 를 공개 스토어에서 가져왔을 때 그 공개 버전.
    /// 지금 버전과 다르면(공개 페이지가 아직 이전 버전) 다음 확인 때 다시 가져옴
    /// </summary>
    public string? StoreDateVersion { get; set; }
    public string? ReleaseNotes { get; set; }
    public string? Url { get; set; }
}

public sealed class AppState
{
    public Dictionary<string, Snapshot> Snapshots { get; set; } = new();
    public DateTime? LastCheckedLocal { get; set; }
    public List<StoreEvent> History { get; set; } = new();
    /// <summary>
    /// 계정 조회가 막혔을 때(한도 초과 등) 대신 읽은 공개 스토어 정보. 표시용이며 변경 감지에는 쓰지 않음
    /// (빌드 번호가 없어서 비교하면 거짓 '업데이트'가 생김)
    /// </summary>
    public Dictionary<string, Snapshot> PublicInfo { get; set; } = new();
    /// <summary>계정별 조회 한도 초과 대기 끝 시각 (UTC). 앱을 다시 켜도 그때까지 쉼</summary>
    public Dictionary<string, DateTime> QuotaUntil { get; set; } = new();
}

public enum EventKind
{
    Registered,   // 신규 등록(첫 공개)
    Updated,      // 업데이트 공개
    InReview,     // 심사 제출/심사 중
    Approved,     // 승인 (출시 대기)
    Rejected,     // 거절
    Removed,      // 스토어에서 내려감
    TestBuild,    // 새 테스트 빌드 (TestFlight 업로드 등, 스토어 공개 아님)
}

/// <summary>감지된 변경 1건 = 알림 1건</summary>
public sealed class StoreEvent
{
    public EventKind Kind { get; set; }
    public Platform Platform { get; set; }
    public string AppKey { get; set; } = "";
    public string AppName { get; set; } = "";
    public string? Version { get; set; }
    public string? PreviousVersion { get; set; }
    public string? Build { get; set; }
    public string? Track { get; set; }
    /// <summary>스토어 기준 날짜가 있으면 그 값, 없으면 감지 시각</summary>
    public DateTime Date { get; set; }
    public bool DateFromStore { get; set; }
    public DateTime DetectedAt { get; set; } = DateTime.Now;
    public string? Url { get; set; }
    /// <summary>예약 메모 (있을 때)</summary>
    public string? Memo { get; set; }
    /// <summary>예약에 지정된 양식들을 채운 결과</summary>
    public List<FilledReport> Reports { get; set; } = new();
    /// <summary>같은 예약에서 아직 안 올라간 대상 (예: "내 게임 iOS")</summary>
    public string? WaitingFor { get; set; }

    public bool IsPublished => Kind is EventKind.Registered or EventKind.Updated;
}

public sealed class FilledReport
{
    public string TemplateName { get; set; } = "";
    public string Text { get; set; } = "";
}
