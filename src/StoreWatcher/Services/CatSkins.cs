namespace StoreWatcher.Services;

/// <summary>
/// 고양이 스킨: 앱에 들어 있는 색 스킨(Assets/Cat/&lt;id&gt;/) 또는 내 그림 폴더.
/// 새 색 스킨은 scripts/cat_sprites.py 의 SKINS 와 BuiltIn 에 같은 id 로 추가.
/// </summary>
public static class CatSkins
{
    public const string Default = "cheese";
    public const string Custom = "custom";

    public static readonly (string Id, string Label)[] BuiltIn =
    {
        ("cheese", "치즈"),
        ("mackerel", "고등어"),
        ("russian", "러시안블루"),
        ("tuxedo", "턱시도"),
        ("white", "흰둥이"),
        ("retriever", "리트리버"),
        ("corgi", "웰시코기"),
        ("tabby", "줄무늬 (걸어 다님)"),
    };

    /// <summary>있으면 가끔 화면 아래를 걸어 다님 (왼쪽을 보는 그림, 오른쪽으로 갈 땐 뒤집음)</summary>
    public static readonly string[] WalkFrames = { "walk_0", "walk_1", "walk_2", "walk_3" };

    /// <summary>머리 위 표시(!) 가로 위치 (그림 왼쪽에서, 논리 px)</summary>
    public static double MarkerX(string id) => id == "tabby" ? 50 : 100;

    /// <summary>고양이 동작에 쓰는 그림 (파일 이름 = 이름.png)</summary>
    public static readonly string[] Frames =
        { "idle_0", "idle_1", "blink", "sleep_0", "sleep_1", "alert_0", "alert_1", "happy_0", "happy_1" };

    /// <summary>내 그림 폴더에 없는 그림은 비슷한 그림으로 대신 (마지막엔 idle_0)</summary>
    private static readonly Dictionary<string, string[]> Fallbacks = new()
    {
        ["idle_0"] = Array.Empty<string>(),
        ["idle_1"] = new[] { "idle_0" },
        ["blink"] = new[] { "idle_0" },
        ["sleep_0"] = new[] { "idle_0" },
        ["sleep_1"] = new[] { "sleep_0", "idle_0" },
        ["alert_0"] = new[] { "idle_0" },
        ["alert_1"] = new[] { "alert_0", "idle_0" },
        ["happy_0"] = new[] { "idle_0" },
        ["happy_1"] = new[] { "happy_0", "idle_0" },
    };

    public static bool IsBuiltIn(string? id) => BuiltIn.Any(b => b.Id == id);

    public static bool IsDog(string id) => id is "retriever" or "corgi";

    /// <summary>설정값을 실제로 쓸 스킨 id 로 (모르는 값·폴더 없는 내 그림 → 기본)</summary>
    public static string Resolve(AppConfig cfg) =>
        cfg.CatSkin == Custom && IsUsableFolder(cfg.CatSkinFolder) ? Custom
        : IsBuiltIn(cfg.CatSkin) ? cfg.CatSkin
        : Default;

    public static string Label(string id) =>
        id == Custom ? "내 그림" : BuiltIn.FirstOrDefault(b => b.Id == id).Label ?? id;

    /// <summary>내 그림 폴더로 쓸 수 있는지 (최소한 idle_0.png 필요)</summary>
    public static bool IsUsableFolder(string? folder) =>
        folder != null && File.Exists(Path.Combine(folder, "idle_0.png"));

    /// <summary>내 그림 폴더에서 이 동작에 쓸 파일 (없으면 비슷한 그림, 그것도 없으면 null)</summary>
    public static string? CustomFile(string folder, string frame)
    {
        foreach (var name in new[] { frame }.Concat(Fallbacks.GetValueOrDefault(frame, new[] { "idle_0" })))
        {
            var path = Path.Combine(folder, name + ".png");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>내 그림 폴더에 없는 그림 이름</summary>
    public static List<string> MissingFrames(string folder) =>
        Frames.Where(f => !File.Exists(Path.Combine(folder, f + ".png"))).ToList();
}
