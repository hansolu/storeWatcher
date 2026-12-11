using System.Text.Json;

namespace StoreWatcher.Services;

/// <summary>
/// 팀 설정 파일 (team.storewatcher): 한 사람이 연결한 계정(키 포함)·감시 앱·보고 양식을 담아
/// 팀용 zip 에 같이 넣으면, 팀원은 풀어서 실행만 하면 바로 쓸 수 있게 함 (TeamBootstrap).
/// ⚠ 비밀번호 없이 키가 그대로 들어 있음 → 파일·zip 자체를 키처럼 다뤄야 함.
/// Slack 주소·메시지 예약·고양이 위치 같은 개인 설정은 담지 않음 (팀원마다 Slack 중복 전송 방지).
/// </summary>
public static class TeamConfig
{
    public const string FileName = "team.storewatcher";
    private const string Format = "storewatcher-team";

    public sealed class Bundle
    {
        public int Version { get; set; } = 1;
        public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.Now;
        public List<SharedAccount> Accounts { get; set; } = new();
        public List<WatchTarget> Targets { get; set; } = new();
        public List<MessageTemplate> Templates { get; set; } = new();
    }

    public sealed class SharedAccount
    {
        public Account Account { get; set; } = new();
        /// <summary>JSON 키 또는 .p8 내용</summary>
        public string Secret { get; set; } = "";
    }

    private sealed class Envelope
    {
        public string Format { get; set; } = "";
        public int V { get; set; } = 1;
        public string Note { get; set; } = "";
        public Bundle? Bundle { get; set; }
    }

    public sealed record MergeResult(int AccountsAdded, int AccountsUpdated, int TargetsAdded, int TemplatesAdded);

    // ───────────── 만들기 ─────────────

    /// <summary>현재 설정에서 팀 설정 묶음 만들기. 키를 읽을 수 없는 계정은 빠짐 (missing 에 이름)</summary>
    public static Bundle Create(AppConfig cfg, Func<string, string?> secretFor, out List<string> missing)
    {
        missing = new List<string>();
        var b = new Bundle();
        foreach (var a in cfg.Accounts)
        {
            var secret = secretFor(a.Id);
            if (string.IsNullOrEmpty(secret)) { missing.Add(a.DisplayName); continue; }
            b.Accounts.Add(new SharedAccount { Account = Clone(a), Secret = secret });
        }
        var included = b.Accounts.Select(x => x.Account.Id).ToHashSet();
        // 사람마다 맡은 앱이 달라서 내 체크 상태는 넣지 않음. 모두 꺼진 채로 넣고 팀원이 가져온 뒤 직접 고름
        // (앱이 수백 개여도 고르기 전에 전부 확인하느라 API 한도를 쓰지 않게)
        b.Targets = cfg.Targets
            .Where(t => t.AccountId == null || included.Contains(t.AccountId))
            .Select(t => { var c = Clone(t); c.Enabled = false; return c; }).ToList();
        b.Templates = cfg.Templates.Select(Clone).ToList();
        return b;
    }

    // ───────────── 파일 ─────────────

    public static string Serialize(Bundle bundle) =>
        JsonSerializer.Serialize(new Envelope
        {
            Format = Format,
            Note = "StoreWatcher 팀 설정 파일. 개발자 계정 키가 들어 있어요. 팀 밖으로 공유하지 마세요.",
            Bundle = bundle,
        }, Storage.Json);

    public static Bundle Parse(string fileText)
    {
        Envelope? env;
        try { env = JsonSerializer.Deserialize<Envelope>(fileText, Storage.Json); }
        catch (JsonException) { env = null; }
        if (env?.Format != Format || env.Bundle == null) throw new InvalidDataException("StoreWatcher 팀 설정 파일이 아니에요.");
        if (env.V > 1) throw new InvalidDataException("더 새 버전의 StoreWatcher에서 만든 파일이에요. 앱을 업데이트해 주세요.");
        return env.Bundle;
    }

    // ───────────── 팀용 zip 에 동봉된 파일 ─────────────

    /// <summary>
    /// 앱과 함께 들어 있는 team.storewatcher 찾기.
    /// Windows: exe 옆 / Mac: StoreWatcher.app/Contents/MacOS 안 또는 .app 옆
    /// </summary>
    public static string? FindBundledFile()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string> { Path.Combine(baseDir, FileName) };
        var appDir = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.Parent?.Parent; // …/X.app/Contents/MacOS → …/
        if (appDir != null) candidates.Add(Path.Combine(appDir.FullName, FileName));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>동봉 파일이 있고 아직 안 가져왔으면 가져옴. 가져왔으면 결과, 아니면 null</summary>
    public static MergeResult? ImportBundledOnce(AppConfig cfg, Action<string, string> setSecret)
    {
        var path = FindBundledFile();
        if (path == null) return null;
        var text = File.ReadAllText(path);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        if (cfg.ImportedTeamFile == hash) return null;
        var result = Merge(cfg, Parse(text), setSecret);
        cfg.ImportedTeamFile = hash;
        return result;
    }

    // ───────────── 합치기 ─────────────

    /// <summary>
    /// 가져온 묶음을 내 설정에 합침. 이미 있는 계정(같은 서비스 계정 / 같은 Key ID)은 키만 새로 바꾸고,
    /// 이미 있는 앱은 그대로 둠 (내가 끈 앱을 다시 켜지 않음). 보고 양식은 이름이 없을 때만 추가.
    /// </summary>
    public static MergeResult Merge(AppConfig cfg, Bundle b, Action<string, string> setSecret)
    {
        int accAdded = 0, accUpdated = 0, tAdded = 0, tplAdded = 0;
        var idMap = new Dictionary<string, string>();

        foreach (var sa in b.Accounts)
        {
            var a = sa.Account;
            var existing = cfg.Accounts.FirstOrDefault(x => SameAccount(x, a));
            if (existing != null)
            {
                setSecret(existing.Id, sa.Secret);
                idMap[a.Id] = existing.Id;
                accUpdated++;
                continue;
            }
            var copy = Clone(a);
            copy.Id = Guid.NewGuid().ToString("N");
            setSecret(copy.Id, sa.Secret);
            cfg.Accounts.Add(copy);
            idMap[a.Id] = copy.Id;
            accAdded++;
        }

        foreach (var t in b.Targets)
        {
            var accountId = t.AccountId != null && idMap.TryGetValue(t.AccountId, out var mapped) ? mapped : null;
            if (t.AccountId != null && accountId == null) continue; // 계정이 빠진 앱
            var existing = cfg.Targets.FirstOrDefault(x => x.Platform == t.Platform && x.AppKey == t.AppKey);
            if (existing != null)
            {
                existing.AccountId ??= accountId;
                existing.AppleAppId ??= t.AppleAppId;
                continue;
            }
            var copy = Clone(t);
            copy.AccountId = accountId;
            copy.Enabled = false; // 새로 받은 앱은 꺼진 채로 → 각자 맡은 앱만 켬
            cfg.Targets.Add(copy);
            tAdded++;
        }

        foreach (var tpl in b.Templates)
        {
            if (cfg.Templates.Any(x => x.Name == tpl.Name)) continue;
            var copy = Clone(tpl);
            copy.Id = Guid.NewGuid().ToString("N");
            cfg.Templates.Add(copy);
            tplAdded++;
        }

        return new MergeResult(accAdded, accUpdated, tAdded, tplAdded);
    }

    private static bool SameAccount(Account x, Account y) =>
        x.Platform == y.Platform && (x.Platform == Platform.GooglePlay
            ? string.Equals(x.ServiceAccountEmail, y.ServiceAccountEmail, StringComparison.OrdinalIgnoreCase)
            : x.IssuerId == y.IssuerId && x.KeyId == y.KeyId);

    private static T Clone<T>(T v) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, Storage.Json), Storage.Json)!;
}
