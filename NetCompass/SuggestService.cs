using System.Net.Http;
using System.Text.Json;

namespace NetCompass;

/// <summary>検索ボックス用の検索候補（サジェスト）。対応していない検索エンジンでは何も返さない</summary>
public static class SuggestService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) NetCompass");
        return c;
    }

    public static bool IsSupported(string engine) => engine is "Google" or "Bing" or "DuckDuckGo";

    public static async Task<List<string>> GetAsync(string engine, string query, CancellationToken ct)
    {
        var result = new List<string>();
        string q = Uri.EscapeDataString(query);
        string? url = engine switch
        {
            "Google" => $"https://suggestqueries.google.com/complete/search?client=firefox&hl=ja&oe=utf-8&q={q}",
            "Bing" => $"https://api.bing.com/osjson.aspx?query={q}",
            "DuckDuckGo" => $"https://duckduckgo.com/ac/?type=list&q={q}",
            _ => null,   // Yahoo! JAPAN など：公開された候補取得の窓口がないので対応しない
        };
        if (url == null) return result;

        try
        {
            using var res = await Http.GetAsync(url, ct);
            res.EnsureSuccessStatusCode();
            var bytes = await res.Content.ReadAsByteArrayAsync(ct);
            using var doc = JsonDocument.Parse(bytes);
            // 形式は ["入力語", ["候補1", "候補2", ...]] （OpenSearch の標準形式）
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 1
                && root[1].ValueKind == JsonValueKind.Array)
            {
                foreach (var e in root[1].EnumerateArray())
                {
                    var t = e.GetString();
                    if (!string.IsNullOrWhiteSpace(t) && t != query) result.Add(t);
                    if (result.Count >= 8) break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* 次の入力で取り消した（正常） */ }
        catch (Exception ignoredEx1) { Program.LogIgnored("SuggestService.GetAsync", ignoredEx1); /* 取得できなければ候補なし */ }
        return result;
    }
}
