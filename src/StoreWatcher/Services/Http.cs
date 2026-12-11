using System.Net;
using System.Text;

namespace StoreWatcher.Services;

public static class Http
{
    public static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var c = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        return c;
    }

    public static string B64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string B64Url(string s) => B64Url(Encoding.UTF8.GetBytes(s));

    /// <summary>요청 한도 초과 (429, 또는 403 + "quota exceeded" / RESOURCE_EXHAUSTED)</summary>
    public static bool IsQuota(HttpStatusCode status, string body) =>
        status == HttpStatusCode.TooManyRequests ||
        (status == HttpStatusCode.Forbidden &&
         (body.Contains("quota", StringComparison.OrdinalIgnoreCase) || body.Contains("RESOURCE_EXHAUSTED") || body.Contains("rateLimitExceeded")));

    /// <summary>오류 응답 본문까지 포함한 예외</summary>
    public static async Task EnsureOkAsync(HttpResponseMessage resp, string what, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (IsQuota(resp.StatusCode, body))
            throw new QuotaExceededException(what, resp.StatusCode);
        if (body.Length > 300) body = body[..300] + "…";
        throw new HttpRequestException($"{what} 실패 ({(int)resp.StatusCode}): {body}", null, resp.StatusCode);
    }
}

/// <summary>스토어 API 요청 한도를 넘음. 잠시 뒤 저절로 풀림</summary>
public sealed class QuotaExceededException : HttpRequestException
{
    public QuotaExceededException(string what, HttpStatusCode status)
        : base($"{what}: 조회 한도를 넘었어요. 마지막으로 확인한 값을 보여주고, 잠시 뒤 다시 확인해요.", null, status) { }
}
