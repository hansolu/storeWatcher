using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoreWatcher.Services;

/// <summary>
/// 설정/상태 저장 위치
/// - macOS:   ~/Library/Application Support/StoreWatcher
/// - Windows: %APPDATA%\StoreWatcher
/// </summary>
public static class Storage
{
    public static string Dir { get; set; } =
        Environment.GetEnvironmentVariable("STOREWATCHER_DIR") is { Length: > 0 } dir
            ? dir // 개발·테스트용: 설치된 앱과 설정을 분리해서 실행
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StoreWatcher");

    public static string ConfigPath => Path.Combine(Dir, "config.json");
    public static string StatePath => Path.Combine(Dir, "state.json");

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글 그대로 저장
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly object Lock = new();

    public static AppConfig LoadConfig() => Load<AppConfig>(ConfigPath) ?? new AppConfig();
    public static AppState LoadState() => Load<AppState>(StatePath) ?? new AppState();
    public static void Save(AppConfig c) => SaveJson(ConfigPath, c);
    public static void Save(AppState s) => SaveJson(StatePath, s);

    private static T? Load<T>(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"{path} 읽기 실패: {e.Message}");
            // 손상된 파일은 백업해두고 새로 시작
            try { File.Copy(path, path + ".broken", overwrite: true); } catch { }
            return default;
        }
    }

    private static void SaveJson<T>(string path, T value)
    {
        lock (Lock)
        {
            Directory.CreateDirectory(Dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
            File.Move(tmp, path, overwrite: true);
        }
    }
}
