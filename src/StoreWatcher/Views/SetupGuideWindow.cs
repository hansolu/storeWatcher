using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using StoreWatcher.Services;

namespace StoreWatcher.Views;

/// <summary>
/// 계정 연결 도우미: 문서를 찾아보지 않아도 되도록 단계마다
/// 설명 + 해당 페이지 바로 열기 + 복사 + 파일 선택 + 연결 확인을 한 창에서 처리.
/// </summary>
public class SetupGuideWindow : Window
{
    private sealed record Step(string Title, Func<Control> Build, Func<string?>? Block = null);

    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#2F7DE1"));
    private static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#2E9D5B"));
    private static readonly IBrush Warn = Brushes.OrangeRed;

    private readonly Platform _platform;
    private readonly List<Step> _steps;
    private int _index;

    private readonly TextBlock _counter = new() { FontSize = 12, Opacity = 0.6 };
    private readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 5 };
    private readonly ContentControl _body = new();
    private readonly ScrollViewer _scroll;
    private readonly Button _prev = new() { Content = "이전" };
    private readonly Button _next = new() { Content = "다음", Classes = { "accent" } };
    private readonly TextBlock _blockReason = new() { FontSize = 11, Foreground = Warn, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _toast = new() { FontSize = 11, Foreground = Ok, VerticalAlignment = VerticalAlignment.Center };

    // 입력 상태
    private string? _googleJson, _googleEmail, _googleFile;
    private readonly HashSet<string> _tracks = new() { "production" };
    private string? _p8, _p8File;
    private string _issuer = "", _keyId = "";
    private bool _testFlight = true;
    private string _name = "";
    private bool _connecting, _connected;
    private string? _connectedAccountId;
    private string? _resultText;
    private IBrush? _resultColor;

    public SetupGuideWindow(Platform platform) : this(platform, slack: false) { }

    /// <summary>Slack 웹훅 주소 등록 도우미</summary>
    public static SetupGuideWindow ForSlack() => new(Platform.GooglePlay, slack: true);

    /// <summary>Slack 도우미에서 테스트에 성공해 저장한 주소 (없으면 null)</summary>
    public string? SavedSlackUrl { get; private set; }

    private SetupGuideWindow(Platform platform, bool slack)
    {
        _platform = platform;
        _steps = slack ? SlackSteps() : platform == Platform.GooglePlay ? GoogleSteps() : AppleSteps();

        Title = slack ? "Slack 연결 도우미" : platform == Platform.GooglePlay ? "Google Play 연결 도우미" : "App Store 연결 도우미";
        Width = 540; Height = 640; MinWidth = 440; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://StoreWatcher/Assets/app.png")));

        _prev.Click += (_, _) => Go(_index - 1);
        _next.Click += (_, _) =>
        {
            if (_index == _steps.Count - 1) Close();
            else Go(_index + 1);
        };

        _scroll = new ScrollViewer { Content = _body, Padding = new Thickness(0, 0, 14, 0) };

        var header = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 10),
            Children = { _counter, _title, _dots },
        };

        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(0, 10, 0, 0),
        };
        footer.Children.Add(_prev);
        var mid = new StackPanel { Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _blockReason, _toast } };
        Grid.SetColumn(mid, 1);
        footer.Children.Add(mid);
        Grid.SetColumn(_next, 2);
        footer.Children.Add(_next);

        var root = new DockPanel { Margin = new Thickness(18, 14, 18, 14) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(_scroll);
        Content = root;

        Go(0);
    }

    // ═════════════ Google Play ═════════════

    private List<Step> GoogleSteps() => new()
    {
        new("시작하기 전에", () => Panel(
            P("Google Play의 출시 상태를 읽으려면 '서비스 계정'이라는 로봇 계정을 하나 만들고, Play Console에서 그 계정에 읽기 권한을 주면 돼요. 10분쯤 걸려요."),
            H("필요한 것"),
            Bullet("Google Cloud 프로젝트 (없으면 이 도우미에서 만들어요, 무료)"),
            Bullet("Play Console의 '사용자 및 권한' 메뉴를 쓸 수 있는 권한 (관리자·소유자)"),
            Note("Play Console에서 '사용자 및 권한'이 안 보이거나 막혀 있어도 괜찮아요. 1~5단계는 혼자 할 수 있고, 6단계에서 관리자에게 보낼 부탁 문구를 복사해 드려요."),
            H("계정 없이 쓰고 싶다면"),
            P("다른 회사 앱이거나 권한을 받기 어려우면, 계정·앱 탭의 '계정 없이 공개 스토어로 감시할 앱 추가'로 스토어에 공개된 버전만 감시할 수 있어요. (내부 테스트·심사 상태는 알 수 없어요)"))),

        new("Google Cloud 프로젝트 고르기", () => Panel(
            P("서비스 계정은 Google Cloud 프로젝트 안에 만들어요. 이미 쓰는 프로젝트가 있으면 그대로 써도 돼요."),
            LinkButton("새 프로젝트 만들기 페이지 열기", SetupHelp.GcpProjectCreate),
            Numbered(1, "프로젝트 이름에 예를 들어 StoreWatcher 를 넣고 '만들기'를 누르세요."),
            Numbered(2, "만들어지면 화면 맨 위의 프로젝트 선택 상자에 그 프로젝트가 선택돼 있는지 확인하세요."),
            Note("다음 단계들은 모두 '맨 위에 선택된 프로젝트'에 적용돼요. 단계마다 같은 프로젝트인지 한 번씩 확인하면 헷갈리지 않아요."))),

        new("API 2개 켜기", () => Panel(
            P("아래 두 페이지를 차례로 열어 파란 '사용' 버튼을 누르세요. 이미 '관리' 버튼이 보이면 켜져 있는 거예요."),
            LinkButton("① Google Play Android Developer API 열기", SetupHelp.GcpPublisherApi),
            P("출시 상태(트랙·버전·심사)를 읽는 데 써요.", small: true),
            LinkButton("② Google Play Developer Reporting API 열기", SetupHelp.GcpReportingApi),
            P("내 계정의 앱 목록을 자동으로 불러오는 데 써요.", small: true),
            Note("결제 정보 등록을 요구하지 않아요. 무료로 켤 수 있어요."))),

        new("서비스 계정 만들기", () => Panel(
            LinkButton("서비스 계정 만들기 페이지 열기", SetupHelp.GcpServiceAccountCreate),
            Numbered(1, "서비스 계정 이름: StoreWatcher"),
            Numbered(2, "서비스 계정 ID: 자동으로 채워져요. 직접 쓴다면 아래 규칙을 지켜 주세요."),
            Bullet("6~30자, 영어 소문자로 시작"),
            Bullet("영어 소문자·숫자·하이픈(-)만, 하이픈으로 끝나면 안 됨"),
            CopyRow("예시 ID", "storewatcher"),
            Numbered(3, "'만들고 계속하기' → 역할(권한) 단계는 비워 두고 '계속' → '완료'"),
            Note("여기서 역할을 주지 않아도 돼요. 실제 권한은 6단계에서 Play Console이 줘요."))),

        new("JSON 키 만들고 선택하기", () => Panel(
            LinkButton("서비스 계정 목록 열기", SetupHelp.GcpServiceAccounts),
            Numbered(1, "방금 만든 storewatcher@… 계정을 클릭"),
            Numbered(2, "위쪽 '키' 탭 → '키 추가' → '새 키 만들기'"),
            Numbered(3, "'JSON' 선택 → '만들기' → 파일이 다운로드돼요"),
            Numbered(4, "아래 버튼으로 그 파일을 선택하세요"),
            ActionButton("다운로드한 JSON 파일 선택", PickGoogleJsonAsync, accent: true),
            _googleEmail != null
                ? Panel(
                    Status($"✓ {_googleFile}", Ok),
                    CopyRow("서비스 계정 이메일", _googleEmail))
                : Status("아직 선택하지 않았어요.", null),
            Note("이 파일은 비밀번호와 같아요. 연결이 끝나면 StoreWatcher가 내 PC의 키체인(Windows는 자격 증명 보호)에 보관하니, 다운로드 폴더의 파일은 지워도 돼요.")),
            Block: () => _googleJson == null ? "JSON 파일을 선택해야 다음으로 갈 수 있어요." : null),

        new("Play Console에 초대하기", () => Panel(
            P("Play Console에서 위 서비스 계정 이메일을 '사용자'로 초대하면 권한이 생겨요."),
            CopyRow("서비스 계정 이메일", _googleEmail ?? "(JSON 파일을 먼저 선택하세요)"),
            LinkButton("Play Console 열기", SetupHelp.PlayConsole),
            Numbered(1, "왼쪽 메뉴 '사용자 및 권한' → '새 사용자 초대'"),
            Numbered(2, "이메일 주소에 위 이메일을 붙여넣기"),
            Numbered(3, "'앱 권한' 탭 → '앱 추가'로 감시할 앱 선택 (모든 앱이면 '계정 권한' 탭)"),
            Numbered(4, "'앱 정보 보기 및 일괄 보고서 다운로드(읽기 전용)'만 체크 → '사용자 초대'"),
            Note("Play Console에는 '출시 보기' 같은 읽기 전용 출시 권한이 따로 없어요. 먼저 위 읽기 전용 권한만으로 연결해 보고, 나중에 출시 상태 확인에서 권한 오류(403)가 나면 그때 '출시' 항목의 '앱을 테스트 트랙으로 출시' 권한을 추가하세요. StoreWatcher는 그 권한이 있어도 읽기만 해요."),
            Note("서비스 계정은 초대 수락 절차가 없어요. 초대하면 바로 추가돼요. 다만 권한이 실제로 반영되기까지 몇 분~최대 하루 걸릴 수 있어요."),
            H("'사용자 및 권한' 메뉴가 없거나 막혀 있다면"),
            P("계정 소유자나 관리자에게 아래 문구를 보내 초대를 부탁하세요. 초대가 끝나면 다음 단계로 가면 돼요."),
            CopyBox(SetupHelp.GooglePlayInviteRequest(_googleEmail ?? "(서비스 계정 이메일)"), "부탁 문구"))),

        new("연결 확인", GoogleConnectPanel),
    };

    private Control GoogleConnectPanel()
    {
        var name = new TextBox { Text = _name, Watermark = "표시 이름 (예: 회사 계정, 비우면 서비스 계정 이메일)" };
        name.TextChanged += (_, _) => _name = name.Text ?? "";

        var tracks = new StackPanel { Spacing = 2 };
        foreach (var (track, label) in SetupHelp.GoogleTracks)
        {
            var cb = new CheckBox { Content = label, IsChecked = _tracks.Contains(track) };
            cb.IsCheckedChanged += (_, _) => { if (cb.IsChecked == true) _tracks.Add(track); else _tracks.Remove(track); };
            tracks.Children.Add(cb);
        }

        return Panel(
            H("표시 이름"),
            name,
            H("어떤 트랙을 감시할까요?"),
            tracks,
            P("내부 테스트까지 체크하면, 테스트 빌드를 올렸을 때도 알려줘요. 나중에 계정 목록에서 바꿀 수 없으니 필요한 걸 다 골라 주세요. (바꾸려면 계정을 지우고 다시 연결)", small: true),
            ConnectArea(() =>
            {
                if (_googleJson == null) return ("JSON 파일을 먼저 선택하세요. ('JSON 키 만들고 선택하기' 단계)", null);
                if (_tracks.Count == 0) return ("트랙을 하나 이상 골라 주세요.", null);
                var api = new GooglePlayApi(_googleJson);
                var account = new Account
                {
                    Platform = Platform.GooglePlay,
                    DisplayName = string.IsNullOrWhiteSpace(_name) ? api.ClientEmail : _name.Trim(),
                    ServiceAccountEmail = api.ClientEmail,
                    Tracks = SetupHelp.GoogleTracks.Select(t => t.Track).Where(_tracks.Contains).ToList(),
                };
                return (null, (account, _googleJson));
            }));
    }

    private async Task PickGoogleJsonAsync()
    {
        var file = await PickAsync("서비스 계정 JSON 키", "*.json");
        if (file == null) return;
        try
        {
            var api = new GooglePlayApi(file.Value.Text);
            _googleJson = file.Value.Text;
            _googleEmail = api.ClientEmail;
            _googleFile = file.Value.Name;
        }
        catch (Exception ex)
        {
            ShowToast($"이 파일은 쓸 수 없어요: {ex.Message}", Warn);
        }
        Rebuild();
    }

    // ═════════════ App Store ═════════════

    private List<Step> AppleSteps() => new()
    {
        new("시작하기 전에", () => Panel(
            P("App Store Connect에서 'API 키'를 하나 만들어 StoreWatcher에 넣으면, 심사 상태와 TestFlight 빌드까지 읽을 수 있어요. 5분쯤 걸려요."),
            H("필요한 것"),
            Bullet("App Store Connect의 '계정 소유자' 또는 '관리자' 역할 (API 키를 만들 수 있는 역할)"),
            Note("권한이 없으면 관리자에게 키를 만들어 달라고 부탁하면 돼요. 아래 문구를 복사해서 보내세요. 받은 값은 4~5단계에 넣으면 돼요."),
            CopyBox(SetupHelp.AppStoreKeyRequest, "부탁 문구"),
            H("계정 없이 쓰고 싶다면"),
            P("계정·앱 탭의 '계정 없이 공개 스토어로 감시할 앱 추가'로 스토어에 공개된 버전만 감시할 수 있어요. (심사 상태·TestFlight는 알 수 없어요)"))),

        new("API 키 페이지 열기", () => Panel(
            LinkButton("App Store Connect API 페이지 열기", SetupHelp.AscApiKeys),
            P("열리지 않으면: App Store Connect → 사용자 및 액세스 → 위쪽 '통합' 탭 → 왼쪽 'App Store Connect API'", small: true),
            Note("처음 쓰는 팀이면 'API 액세스 요청' 버튼이 보여요. 계정 소유자만 누를 수 있고, 약관 동의 후 바로 쓸 수 있어요."),
            H("왼쪽에 '공유 암호'만 있고 'App Store Connect API'가 없다면"),
            P("관리자(Admin)나 계정 소유자가 아니라서 메뉴가 숨겨진 거예요. 1단계의 부탁 문구를 관리자에게 보내 키를 받아 오세요. 받은 .p8 파일, Issuer ID, Key ID를 4~5단계에 넣으면 돼요."))),

        new("API 키 만들기", () => Panel(
            Numbered(1, "'팀 키' 탭에서 '+' 또는 'API 키 생성' 클릭"),
            Numbered(2, "이름: StoreWatcher"),
            Numbered(3, "액세스: '개발자' → '생성'"),
            Note("'개발자'로 앱 목록이 안 나오거나 권한 오류가 나면 액세스를 '앱 관리'로 한 키를 새로 만들어 주세요. StoreWatcher는 읽기만 해요."))),

        new(".p8 키 파일 받고 선택하기", () => Panel(
            Numbered(1, "키 목록에서 방금 만든 키의 'API 키 다운로드' 클릭"),
            Numbered(2, "AuthKey_XXXXXXXXXX.p8 파일이 다운로드돼요"),
            Numbered(3, "아래 버튼으로 그 파일을 선택하세요"),
            Note("⚠ .p8 파일은 딱 한 번만 받을 수 있어요. 잃어버리면 키를 취소하고 새로 만들어야 해요."),
            ActionButton("다운로드한 .p8 파일 선택", PickP8Async, accent: true),
            _p8 != null
                ? Status($"✓ {_p8File}" + (SetupHelp.KeyIdFromFileName(_p8File ?? "") is { } k ? $" · Key ID {k} 자동 입력" : ""), Ok)
                : Status("아직 선택하지 않았어요.", null)),
            Block: () => _p8 == null ? ".p8 파일을 선택해야 다음으로 갈 수 있어요." : null),

        new("Issuer ID와 Key ID 넣기", AppleIdsPanel,
            Block: () =>
                !SetupHelp.IsValidIssuerId(_issuer) ? "Issuer ID를 넣어 주세요. (8-4-4-4-12 형식)" :
                !SetupHelp.IsValidKeyId(_keyId) ? "Key ID를 넣어 주세요. (영문 대문자·숫자 10자)" : null),

        new("연결 확인", AppleConnectPanel),
    };

    private Control AppleIdsPanel()
    {
        var issuer = new TextBox { Text = _issuer, Watermark = "Issuer ID (예: 57246542-96fe-1a63-e053-0824d011072a)" };
        var keyId = new TextBox { Text = _keyId, Watermark = "Key ID (예: 2X9R4HXF34)" };
        issuer.TextChanged += (_, _) => { _issuer = (issuer.Text ?? "").Trim(); UpdateNav(); };
        keyId.TextChanged += (_, _) => { _keyId = (keyId.Text ?? "").Trim().ToUpperInvariant(); UpdateNav(); };

        return Panel(
            P("같은 App Store Connect API 페이지에서 복사해 붙여넣으세요."),
            LinkButton("App Store Connect API 페이지 열기", SetupHelp.AscApiKeys),
            H("Issuer ID"),
            P("키 목록 위쪽의 'Issuer ID' 옆 '복사'를 누르세요.", small: true),
            issuer,
            H("Key ID"),
            P(".p8 파일 이름(AuthKey_XXXXXXXXXX)에서 자동으로 채워요. 비어 있으면 키 목록의 'Key ID' 열 값을 넣으세요.", small: true),
            keyId);
    }

    private Control AppleConnectPanel()
    {
        var name = new TextBox { Text = _name, Watermark = "표시 이름 (예: 회사 계정)" };
        name.TextChanged += (_, _) => _name = name.Text ?? "";
        var tf = new CheckBox { Content = "TestFlight 빌드도 확인 (새 빌드 업로드, 외부 테스트 베타 심사)", IsChecked = _testFlight };
        tf.IsCheckedChanged += (_, _) => _testFlight = tf.IsChecked == true;

        return Panel(
            H("표시 이름"),
            name,
            tf,
            P("TestFlight는 나중에 계정 목록에서도 켜고 끌 수 있어요.", small: true),
            ConnectArea(() =>
            {
                if (_p8 == null) return (".p8 파일을 먼저 선택하세요.", null);
                if (!SetupHelp.IsValidIssuerId(_issuer) || !SetupHelp.IsValidKeyId(_keyId)) return ("Issuer ID와 Key ID를 확인하세요.", null);
                _ = new AppStoreConnectApi(_issuer, _keyId, _p8); // 키 형식 검증
                var account = new Account
                {
                    Platform = Platform.AppStore,
                    DisplayName = string.IsNullOrWhiteSpace(_name) ? $"App Store ({_keyId})" : _name.Trim(),
                    IssuerId = _issuer,
                    KeyId = _keyId,
                    WatchTestFlight = _testFlight,
                };
                return (null, (account, _p8));
            }));
    }

    private async Task PickP8Async()
    {
        var file = await PickAsync("App Store Connect API 키 (.p8)", "*.p8");
        if (file == null) return;
        try
        {
            using var ec = System.Security.Cryptography.ECDsa.Create();
            ec.ImportFromPem(file.Value.Text);
            _p8 = file.Value.Text;
            _p8File = file.Value.Name;
            if (SetupHelp.KeyIdFromFileName(file.Value.Name) is { } k) _keyId = k;
        }
        catch
        {
            ShowToast("AuthKey_….p8 파일이 아니에요. App Store Connect에서 받은 파일을 그대로 선택하세요.", Warn);
        }
        Rebuild();
    }

    // ═════════════ Slack ═════════════

    private string _slackUrl = "";

    private List<Step> SlackSteps() => new()
    {
        new("시작하기 전에", () => Panel(
            P("Slack 채널에 '웹훅 주소'를 하나 만들어 넣으면, 고양이가 알려주는 스토어 변경 소식이 그 채널에도 같이 와요. 3분쯤 걸려요."),
            H("필요한 것"),
            Bullet("알림을 받을 Slack 채널 (나만 보려면 나 혼자 있는 비공개 채널을 만들어도 돼요)"),
            Bullet("Slack에 로그인된 브라우저"),
            Note("회사 워크스페이스는 앱 설치에 관리자 승인이 필요할 수 있어요. 그럴 땐 3단계에서 승인 요청을 보내고, 승인되면 이어서 하면 돼요."),
            H("이미 웹훅 주소가 있다면"),
            P("4단계로 바로 가서 붙여 넣으면 돼요."),
            H("주의"),
            P("웹훅 주소를 아는 사람은 누구나 그 채널에 글을 올릴 수 있어요. 공개 채널이나 저장소에 올리지 마세요. 팀 설정 파일에도 들어가지 않아서 각자 넣어야 해요.", small: true))),

        new("Slack 앱 만들기", () => Panel(
            LinkButton("Slack 앱 만들기 페이지 열기", SetupHelp.SlackNewApp),
            Numbered(1, "'Create an app' 창에서 'From scratch'를 고르세요."),
            Numbered(2, "App Name에 StoreWatcher를 넣고, 알림을 받을 워크스페이스를 고른 뒤 'Create App'을 누르세요."),
            CopyRow("앱 이름", "StoreWatcher"),
            P("로그인 화면이 나오면 알림을 받을 Slack 계정으로 로그인하세요.", small: true),
            Note("전에 만든 StoreWatcher 앱이 있으면 새로 만들지 말고 앱 목록에서 그 앱을 열어 다음 단계로 가세요."),
            LinkButton("내 Slack 앱 목록 열기", SetupHelp.SlackApps))),

        new("웹훅 켜고 채널 고르기", () => Panel(
            Numbered(1, "왼쪽 메뉴 Features 아래 'Incoming Webhooks'를 누르세요."),
            Numbered(2, "오른쪽 위 'Activate Incoming Webhooks' 스위치를 On으로 켜세요."),
            Numbered(3, "페이지 맨 아래 'Add New Webhook'을 누르세요."),
            Numbered(4, "알림을 받을 채널을 고르고 '허용(Allow)'을 누르세요."),
            Numbered(5, "표에 새로 생긴 Webhook URL 옆 'Copy'를 누르세요. https://hooks.slack.com/services/ 로 시작해요."),
            Note("'Request to Install'(설치 요청)이 보이면 관리자 승인이 필요한 워크스페이스예요. 요청을 보내고, 승인 알림이 오면 이 페이지로 돌아와 3~5번을 하면 돼요. 아래 문구를 관리자에게 같이 보내면 빨라요."),
            CopyBox(SetupHelp.SlackInstallRequest, "부탁 문구"))),

        new("주소 넣고 테스트", SlackConnectStep),
    };

    private Control SlackConnectStep()
    {
        var box = new TextBox { Text = _slackUrl, Watermark = "https://hooks.slack.com/services/…", FontFamily = new FontFamily("Menlo, Consolas, monospace") };
        var check = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        void Validate()
        {
            var t = _slackUrl.Trim();
            check.Text = t.Length == 0 ? "" : SetupHelp.IsSlackWebhook(t) ? "✓ 웹훅 주소 모양이 맞아요" : "https://hooks.slack.com/services/ 로 시작하는 주소 전체를 붙여 넣어 주세요.";
            check.Foreground = SetupHelp.IsSlackWebhook(t) ? Ok : Warn;
        }
        box.TextChanged += (_, _) => { _slackUrl = box.Text ?? ""; _connected = false; Validate(); };
        Validate();

        var paste = new Button { Content = "클립보드에서 붙여넣기", HorizontalAlignment = HorizontalAlignment.Left };
        paste.Click += async (_, _) =>
        {
            if (Clipboard == null) return;
            var text = await Clipboard.TryGetTextAsync();
            if (!string.IsNullOrWhiteSpace(text)) box.Text = text.Trim();
        };

        var send = new Button
        {
            Content = _connecting ? "보내는 중…" : _connected ? "연결됨 ✓" : "테스트 메시지 보내고 저장",
            Classes = { "accent" },
            IsEnabled = !_connecting && !_connected,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
        };
        send.Click += async (_, _) =>
        {
            var url = _slackUrl.Trim();
            if (!SetupHelp.IsSlackWebhook(url))
            {
                SetResult("https://hooks.slack.com/services/ 로 시작하는 주소 전체를 붙여 넣어 주세요.", Warn);
                return;
            }
            _connecting = true;
            SetResult("Slack에 테스트 메시지를 보내는 중…", null);
            try
            {
                await Messages.PostSlackAsync(url, ":white_check_mark: StoreWatcher 연결 테스트\n앞으로 스토어 변경 소식이 이 채널로 와요.");
                App.Instance.Config.SlackWebhookUrl = url;
                App.Instance.SaveConfig();
                SavedSlackUrl = url;
                _connected = true;
                SetResult("연결됐어요! 채널에 테스트 메시지가 왔는지 확인하세요. 이제 출시·업데이트·심사 소식이 이 채널로도 와요. 이 창을 닫으면 끝이에요.", Ok);
            }
            catch (Exception ex)
            {
                SetResult(SetupHelp.ExplainSlack(ex), Warn);
            }
            finally
            {
                _connecting = false;
                Rebuild();
            }
        };

        var panel = Panel(
            P("3단계에서 복사한 Webhook URL을 붙여 넣고 테스트를 누르세요. 채널에 테스트 메시지가 가면 저장돼요."),
            box, check, paste, send);
        if (!string.IsNullOrWhiteSpace(App.Instance.Config.SlackWebhookUrl) && !_connected)
            panel.Children.Add(P("지금 저장된 Slack 주소가 있어요. 새 주소로 테스트에 성공하면 바뀌어요.", small: true));
        if (_resultText != null)
            panel.Children.Add(new Border { Classes = { "card" }, Child = ResultText() });
        return panel;
    }

    // ═════════════ 연결 ═════════════

    private Control ConnectArea(Func<(string? Error, (Account Account, string Secret)? Ready)> prepare)
    {
        var btn = new Button
        {
            Content = _connecting ? "연결 확인 중…" : _connected ? "연결됨 ✓" : "연결 확인 후 추가",
            Classes = { "accent" },
            IsEnabled = !_connecting && !_connected,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
        };
        btn.Click += async (_, _) =>
        {
            (string? Error, (Account Account, string Secret)? Ready) r;
            try { r = prepare(); }
            catch (Exception ex) { r = (SetupHelp.Explain(_platform, ex) ?? ex.Message, null); }
            if (r.Ready is not { } ready)
            {
                SetResult(r.Error, Warn);
                return;
            }

            _connecting = true;
            SetResult("연결 확인 중… 내 계정의 앱 목록을 불러오고 있어요.", null);
            try
            {
                var added = await App.Instance.AddAccountAsync(ready.Account, ready.Secret);
                _connected = true;
                _connectedAccountId = ready.Account.Id;
                var total = App.Instance.Config.Targets.Count(t => t.AccountId == ready.Account.Id);
                SetResult(total > 0
                        ? $"연결됐어요! 앱 {total}개를 감시해요{(added < total ? $" (새로 추가 {added}개)" : "")}. 이 창을 닫으면 끝이에요. 고양이가 변경을 알려줄 거예요."
                        : "연결은 됐지만 볼 수 있는 앱이 없어요. 권한에 감시할 앱이 포함돼 있는지 확인하세요. 권한을 고친 뒤 계정 목록의 '앱 다시 불러오기'를 누르면 돼요.",
                    total > 0 ? Ok : Warn);
            }
            catch (Exception ex)
            {
                var hint = SetupHelp.Explain(_platform, ex);
                SetResult(hint != null ? $"{hint}\n\n원래 오류: {Shorten(ex.Message)}" : $"연결 실패: {Shorten(ex.Message)}", Warn);
            }
            finally
            {
                _connecting = false;
                Rebuild();
            }
        };

        var panel = Panel(btn);
        if (_resultText != null)
            panel.Children.Add(new Border
            {
                Classes = { "card" },
                Child = ResultText(),
            });
        if (_connectedAccountId != null && App.Instance.Config.Targets.Any(t => t.AccountId == _connectedAccountId))
        {
            var pick = new Button { Content = "감시할 앱 고르기", Classes = { "accent" }, HorizontalAlignment = HorizontalAlignment.Left };
            pick.Click += (_, _) => App.Instance.ShowAppPicker(_connectedAccountId, this);
            panel.Children.Add(P("원하지 않는 앱이 있으면 체크를 끄세요. 나중에 계정·앱 탭에서도 바꿀 수 있어요.", small: true));
            panel.Children.Add(pick);
        }
        return panel;
    }

    private SelectableTextBlock ResultText()
    {
        var t = new SelectableTextBlock { Text = _resultText, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        if (_resultColor != null) t.Foreground = _resultColor;
        return t;
    }

    private void SetResult(string? text, IBrush? color)
    {
        _resultText = text;
        _resultColor = color;
        Rebuild();
    }

    private static string Shorten(string s) => s.Length > 400 ? s[..400] + "…" : s;

    // ═════════════ 화면 전환 ═════════════

    private void Go(int index)
    {
        _index = Math.Clamp(index, 0, _steps.Count - 1);
        Rebuild();
        _scroll.Offset = default;
    }

    private void Rebuild()
    {
        var step = _steps[_index];
        _counter.Text = $"{_index + 1} / {_steps.Count} 단계";
        _title.Text = step.Title;
        _body.Content = step.Build();

        _dots.Children.Clear();
        for (var i = 0; i < _steps.Count; i++)
        {
            var target = i;
            var dot = new Button
            {
                Width = 22, Height = 6, Padding = default, MinHeight = 0, CornerRadius = new CornerRadius(3),
                Background = i <= _index ? Accent : new SolidColorBrush(Color.Parse("#40808080")),
                BorderThickness = default,
            };
            ToolTip.SetTip(dot, _steps[i].Title);
            dot.Click += (_, _) => Go(target);
            _dots.Children.Add(dot);
        }
        UpdateNav();
    }

    private void UpdateNav()
    {
        var last = _index == _steps.Count - 1;
        var block = _steps[_index].Block?.Invoke();
        _prev.IsEnabled = _index > 0;
        _next.Content = last ? (_connected ? "완료" : "닫기") : "다음";
        _next.IsEnabled = last || block == null;
        _blockReason.Text = last ? "" : block ?? "";
    }

    private async void ShowToast(string text, IBrush color)
    {
        _toast.Text = text;
        _toast.Foreground = color;
        await Task.Delay(3000);
        if (_toast.Text == text) _toast.Text = "";
    }

    // ═════════════ 구성 요소 ═════════════

    private static StackPanel Panel(params Control[] children)
    {
        var p = new StackPanel { Spacing = 8 };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private static TextBlock P(string text, bool small = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = small ? 11 : 13, Opacity = small ? 0.7 : 1,
    };

    private static TextBlock H(string text) => new()
    {
        Text = text, FontSize = 14, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0),
    };

    private static Control Bullet(string text) => Row("•", text);

    private static Control Numbered(int n, string text) => Row($"{n}.", text);

    private static Grid Row(string mark, string text)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*") };
        g.Children.Add(new TextBlock { Text = mark, FontSize = 13, Opacity = 0.7 });
        var t = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return g;
    }

    private static Border Note(string text) => new()
    {
        Background = new SolidColorBrush(Color.Parse("#1A2F7DE1")),
        BorderBrush = new SolidColorBrush(Color.Parse("#552F7DE1")),
        BorderThickness = new Thickness(3, 0, 0, 0),
        Padding = new Thickness(10, 8),
        Margin = new Thickness(0, 4, 0, 0),
        Child = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap },
    };

    private static TextBlock Status(string text, IBrush? color)
    {
        var t = new TextBlock { Text = text, FontSize = 12, Opacity = color == null ? 0.6 : 1, TextWrapping = TextWrapping.Wrap };
        if (color != null) t.Foreground = color;
        return t;
    }

    private Button LinkButton(string label, string url)
    {
        var b = new Button { Content = $"{label}  ↗", HorizontalAlignment = HorizontalAlignment.Left };
        ToolTip.SetTip(b, url);
        b.Click += (_, _) => OsIntegration.Open(url);
        return b;
    }

    private Button ActionButton(string label, Func<Task> run, bool accent = false)
    {
        var b = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left };
        if (accent) b.Classes.Add("accent");
        b.Click += async (_, _) => await run();
        return b;
    }

    private Control CopyRow(string label, string value)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        g.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = label, FontSize = 11, Opacity = 0.6 },
                new SelectableTextBlock { Text = value, FontSize = 13, FontFamily = new FontFamily("Menlo, Consolas, monospace"), TextWrapping = TextWrapping.Wrap },
            },
        });
        var copy = new Button { Content = "복사", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        copy.Click += async (_, _) => await CopyAsync(value, label);
        Grid.SetColumn(copy, 1);
        g.Children.Add(copy);
        return new Border { Classes = { "card" }, Child = g };
    }

    private Control CopyBox(string text, string label)
    {
        var copy = new Button { Content = $"{label} 복사", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
        copy.Click += async (_, _) => await CopyAsync(text, label);
        return new Border
        {
            Classes = { "card" },
            Child = Panel(new SelectableTextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap }, copy),
        };
    }

    private async Task CopyAsync(string text, string what)
    {
        if (Clipboard != null) await Clipboard.SetTextAsync(text);
        ShowToast($"{what} 복사됨", Ok);
    }

    private async Task<(string Name, string Text)?> PickAsync(string title, string pattern)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType(title) { Patterns = new[] { pattern } }, FilePickerFileTypes.All },
        });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        using var reader = new StreamReader(stream);
        return (files[0].Name, await reader.ReadToEndAsync());
    }
}
