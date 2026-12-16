using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace StoreWatcher.Services;

/// <summary>계정 연결 도우미용 문구·검사 (UI 없이 테스트 가능)</summary>
public static class SetupHelp
{
    // ───────────── 바로가기 주소 ─────────────

    public const string GcpProjectCreate = "https://console.cloud.google.com/projectcreate";
    public const string GcpPublisherApi = "https://console.cloud.google.com/apis/library/androidpublisher.googleapis.com";
    public const string GcpReportingApi = "https://console.cloud.google.com/apis/library/playdeveloperreporting.googleapis.com";
    public const string GcpServiceAccountCreate = "https://console.cloud.google.com/iam-admin/serviceaccounts/create";
    public const string GcpServiceAccounts = "https://console.cloud.google.com/iam-admin/serviceaccounts";
    public const string PlayConsole = "https://play.google.com/console";
    public const string AscApiKeys = "https://appstoreconnect.apple.com/access/integrations/api";
    public const string SlackNewApp = "https://api.slack.com/apps?new_app=1";
    public const string SlackApps = "https://api.slack.com/apps";

    public static readonly (string Track, string Label)[] GoogleTracks =
    {
        ("production", "프로덕션 (스토어 공개)"),
        ("beta", "오픈 테스트 (beta)"),
        ("alpha", "비공개 테스트 (alpha)"),
        ("internal", "내부 테스트 (internal)"),
    };

    // ───────────── 입력값 검사 ─────────────

    /// <summary>Google Cloud 서비스 계정 ID 규칙: 6~30자, 소문자로 시작, 소문자·숫자·하이픈, 하이픈으로 끝나지 않음</summary>
    public static bool IsValidServiceAccountId(string id) =>
        Regex.IsMatch(id, "^[a-z][a-z0-9-]{4,28}[a-z0-9]$");

    /// <summary>Apple Issuer ID는 UUID 형식</summary>
    public static bool IsValidIssuerId(string s) =>
        Guid.TryParseExact(s.Trim(), "D", out _);

    /// <summary>Apple Key ID는 영문 대문자·숫자 10자</summary>
    public static bool IsValidKeyId(string s) =>
        Regex.IsMatch(s.Trim(), "^[A-Z0-9]{10}$");

    /// <summary>다운로드한 파일 이름(AuthKey_ABCDE12345.p8)에서 Key ID 추출</summary>
    public static string? KeyIdFromFileName(string fileName)
    {
        var m = Regex.Match(Path.GetFileName(fileName), @"^AuthKey_([A-Z0-9]{10})(\s*\(\d+\))?\.p8$", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>Slack Incoming Webhook 주소인지 (https://hooks.slack.com/services/T…/B…/…)</summary>
    public static bool IsSlackWebhook(string? s)
    {
        if (!Uri.TryCreate(s?.Trim(), UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttps || !u.Host.Equals("hooks.slack.com", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = u.AbsolutePath.Trim('/').Split('/');
        return parts.Length == 4 && parts[0] == "services" && parts.Skip(1).All(x => x.Length > 0);
    }

    // ───────────── 관리자에게 보낼 부탁 문구 ─────────────

    public static string GooglePlayInviteRequest(string serviceAccountEmail) =>
        $"""
        안녕하세요. 앱 출시 상태 알림 도구(StoreWatcher)를 연결하려고 해요.
        Play Console → 사용자 및 권한 → 새 사용자 초대에서 아래 이메일을 초대해 주실 수 있을까요?

        이메일: {serviceAccountEmail}
        권한: 감시할 앱에 '앱 정보 보기 및 일괄 보고서 다운로드(읽기 전용)'
        (출시 상태만 읽어요. 혹시 출시 상태 조회에서 권한 오류가 나면 '앱을 테스트 트랙으로 출시' 권한을 추가로 부탁드릴게요.)
        """;

    public const string AppStoreKeyRequest =
        """
        안녕하세요. 앱 출시 상태 알림 도구(StoreWatcher)를 연결하려고 해요.
        App Store Connect → 사용자 및 액세스 → 통합 → App Store Connect API → 팀 키에서
        키를 하나 만들어 주실 수 있을까요? (이름: StoreWatcher, 액세스: 개발자)

        필요한 것: Issuer ID, Key ID, 다운로드한 .p8 파일
        (.p8 파일은 한 번만 받을 수 있고 비밀번호와 같으니 메신저 공개 채널 말고 안전하게 전달해 주세요.)
        """;

    public const string SlackInstallRequest =
        """
        안녕하세요. 앱 출시·업데이트 알림 도구(StoreWatcher)의 알림을 Slack 채널로 받으려고 해요.
        제가 만든 'StoreWatcher' Slack 앱의 설치 요청(Incoming Webhook)을 승인해 주실 수 있을까요?

        하는 일: 정해 둔 채널 하나에 스토어 변경 알림 메시지만 보내요. (메시지를 읽거나 다른 채널에 접근하지 않아요)
        """;

    // ───────────── 오류 설명 ─────────────

    /// <summary>연결 실패 오류를 '무엇을 하면 되는지'로 바꿔 설명. 모르는 오류면 null</summary>
    public static string? Explain(Platform platform, Exception ex)
    {
        var msg = ex.Message;
        var status = (ex as HttpRequestException)?.StatusCode;

        if (ex is QuotaExceededException)
            return "스토어 조회 한도를 넘었어요. 감시하는 앱이 아주 많거나 짧은 시간에 여러 번 확인하면 생겨요. 잠시(수십 분~하루) 뒤 저절로 풀려요. 계정 연결은 키가 맞으면 그대로 두고 나중에 다시 확인하면 돼요.";

        if (ex is HttpRequestException { StatusCode: null } || ex is TaskCanceledException)
            return "인터넷 연결을 확인한 뒤 다시 시도하세요. (회사 방화벽·VPN이 막고 있을 수도 있어요)";

        if (platform == Platform.GooglePlay)
        {
            if (Has(msg, "SERVICE_DISABLED", "has not been used in project", "it is disabled"))
                return "Google Cloud에서 API가 아직 꺼져 있어요. 'API 2개 켜기' 단계에서 두 API 모두 '사용'을 눌렀는지 확인하세요. 켠 직후라면 몇 분 뒤 다시 시도하세요.";
            if (Has(msg, "invalid_grant", "invalid_client", "account not found"))
                return "JSON 키가 삭제됐거나 더 이상 쓸 수 없어요. 'JSON 키 만들기' 단계에서 새 키를 만들어 다시 선택하세요. (PC 시계가 크게 틀려도 이 오류가 나요)";
            if (status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized || Has(msg, "PERMISSION_DENIED", "does not have permission"))
                return "Play Console에서 이 서비스 계정에 아직 권한이 없어요. 'Play Console에 초대' 단계를 확인하세요. 방금 초대했다면 반영까지 몇 분~최대 하루 걸릴 수 있어요. 도우미를 닫았다가 나중에 다시 '연결 확인'을 눌러도 돼요.";
        }
        else
        {
            if (status == HttpStatusCode.Unauthorized || Has(msg, "NOT_AUTHORIZED"))
                return "Issuer ID, Key ID, .p8 파일이 서로 맞지 않아요. 세 가지가 같은 키의 값인지 확인하세요. 키를 '취소(Revoke)'했다면 새로 만들어야 해요.";
            if (status == HttpStatusCode.Forbidden || Has(msg, "FORBIDDEN"))
                return "키의 액세스 권한이 부족해요. App Store Connect에서 액세스를 '앱 관리'로 한 키를 새로 만들어 보세요.";
            if (ex is ArgumentException or System.Security.Cryptography.CryptographicException)
                return ".p8 파일이 올바르지 않아요. App Store Connect에서 받은 AuthKey_….p8 파일을 그대로 선택하세요.";
        }
        return null;
    }

    /// <summary>Slack 웹훅 전송 실패를 '무엇을 하면 되는지'로 설명</summary>
    public static string ExplainSlack(Exception ex)
    {
        var msg = ex.Message;
        var status = (ex as HttpRequestException)?.StatusCode;
        if (ex is HttpRequestException { StatusCode: null } || ex is TaskCanceledException)
            return "인터넷 연결을 확인한 뒤 다시 시도하세요. (회사 방화벽·VPN이 막고 있을 수도 있어요)";
        if (Has(msg, "channel_is_archived") || status == HttpStatusCode.Gone)
            return "웹훅이 연결된 채널이 보관(Archive)됐어요. 다른 채널로 웹훅을 새로 만들어 주소를 바꿔 넣으세요.";
        if (Has(msg, "channel_not_found"))
            return "웹훅이 연결된 채널을 찾을 수 없어요. 채널이 지워졌다면 웹훅을 새로 만들어 주소를 바꿔 넣으세요.";
        if (Has(msg, "action_prohibited"))
            return "워크스페이스 관리자가 이 웹훅 사용을 막았어요. 관리자에게 StoreWatcher 앱 허용을 부탁하세요.";
        if (Has(msg, "invalid_token", "no_service", "no_team", "no_active_hooks") || status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            return "이 주소의 웹훅을 찾을 수 없어요. 주소를 끝까지 복사했는지 확인하세요. 웹훅이나 앱을 지웠다면 3단계에서 웹훅을 새로 만들어야 해요.";
        return $"보내지 못했어요: {msg}";
    }

    private static bool Has(string s, params string[] keys) =>
        keys.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));
}
