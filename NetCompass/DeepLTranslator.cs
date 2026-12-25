using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace NetCompass;

/// <summary>
/// DeepL API（v2/translate）。送るのは「翻訳する文」と言語コードだけ。
/// キーが ":fx" で終わるのは無料版で、接続先が有料版と異なる。
/// 参照: https://developers.deepl.com/docs/getting-started/auth
/// </summary>
public sealed class DeepLTranslator : ITranslator
{
    private const int MaxItemsPerRequest = 50;       // DeepL の上限
    private const int MaxCharsPerRequest = 10000;    // 本文の上限（128KiB）を超えない量
    private const int MaxRetries = 2;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private static HttpClient? _http;
    private static HttpClient Http => _http ??= new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

    public string Name => "DeepL";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(TranslatorSecret.Load());

    public async Task<IReadOnlyList<TranslatedText>> TranslateAsync(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct)
    {
        var key = TranslatorSecret.Load();
        if (string.IsNullOrWhiteSpace(key))
            throw new TranslateException(TranslateError.NotConfigured, "APIキーが設定されていません。環境設定の「翻訳」で、DeepL のAPIキーを入力してください。");
        var url = key.EndsWith(":fx", StringComparison.Ordinal)
            ? "https://api-free.deepl.com/v2/translate" : "https://api.deepl.com/v2/translate";

        var result = new List<TranslatedText>(texts.Count);
        int i = 0;
        while (i < texts.Count)
        {
            var batch = new List<string>();
            int chars = 0;
            while (i < texts.Count && batch.Count < MaxItemsPerRequest
                   && (batch.Count == 0 || chars + texts[i].Length <= MaxCharsPerRequest))
            {
                chars += texts[i].Length;
                batch.Add(texts[i++]);
            }
            var payload = new Dictionary<string, object> { ["text"] = batch, ["target_lang"] = Target(to) };
            if (from != null) payload["source_lang"] = from.Split('-')[0].ToUpperInvariant();
            result.AddRange(await SendAsync(url, key, JsonSerializer.SerializeToUtf8Bytes(payload), batch.Count, ct));
        }
        return result;
    }

    // NetCompass の言語コード → DeepL の翻訳先コード
    private static string Target(string code) => code switch
    {
        "en" => "EN-US",
        "pt" => "PT-BR",
        _ => code.ToUpperInvariant(),   // zh-Hans → ZH-HANS など
    };

    private static async Task<List<TranslatedText>> SendAsync(string url, string key, byte[] body, int expected, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + key);
                req.Content = new ByteArrayContent(body);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

                using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (res.IsSuccessStatusCode)
                    return Parse(await res.Content.ReadAsStringAsync(timeout.Token), expected);

                int code = (int)res.StatusCode;
                if (code is 429 or 500 or 502 or 503 or 504 or 529 && attempt < MaxRetries)
                {
                    var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1 + attempt);
                    if (wait <= TimeSpan.FromSeconds(5)) { await Task.Delay(wait, ct); continue; }
                }
                throw Map(code);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException ex)
            {
                if (attempt < MaxRetries) continue;
                throw new TranslateException(TranslateError.Timeout, "翻訳サーバーからの応答がありません（時間切れ）。しばらくしてからもう一度お試しください。", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new TranslateException(TranslateError.Network, "翻訳サーバーに接続できません。インターネット接続やプロキシの設定を確認してください。", ex);
            }
        }
    }

    private static List<TranslatedText> Parse(string json, int expected)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = doc.RootElement.GetProperty("translations").EnumerateArray().Select(t => new TranslatedText(
                t.GetProperty("text").GetString() ?? "",
                t.TryGetProperty("detected_source_language", out var l) ? l.GetString()?.ToLowerInvariant() : null)).ToList();
            if (list.Count != expected) throw new FormatException();
            return list;
        }
        catch (Exception ex)
        {
            throw new TranslateException(TranslateError.Unknown, "翻訳サーバーから想定外の応答がありました。", ex);
        }
    }

    private static TranslateException Map(int http) => http switch
    {
        400 => new(TranslateError.BadRequest, "翻訳の要求が受け付けられませんでした。翻訳先の言語を確認してください。"),
        401 or 403 => new(TranslateError.Unauthorized, "DeepL のAPIキーが正しくないか、無効です。環境設定の「翻訳」で確認してください。"),
        413 => new(TranslateError.TooLarge, "翻訳する文章が長すぎます。選択範囲を短くしてください。"),
        429 => new(TranslateError.RateLimited, "翻訳の利用制限に達しました。しばらく待ってからもう一度お試しください。"),
        456 => new(TranslateError.Forbidden, "DeepL の利用できる文字数の上限に達しました。DeepL のアカウント画面で確認してください。"),
        >= 500 => new(TranslateError.Server, "翻訳サーバー側で問題が起きています。しばらくしてからもう一度お試しください。"),
        _ => new(TranslateError.Unknown, $"翻訳に失敗しました（HTTP {http}）。"),
    };
}
