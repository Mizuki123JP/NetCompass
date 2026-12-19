using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>
/// Microsoft Translator（Azure AI Translator）Text Translation v3.0 を、C# の HttpClient で呼ぶ。
/// 送るのは「翻訳する文」と言語コードだけ（ページのURLや入力内容は渡さない）。キーは呼ぶたびに TranslatorSecret から読む。
/// 参照: https://learn.microsoft.com/azure/ai-services/translator/text-translation/overview
/// </summary>
public sealed class MicrosoftTranslator : ITranslator
{
    // グローバルエンドポイント。リソースの場所（リージョン）は Ocp-Apim-Subscription-Region ヘッダーで伝える
    private const string Endpoint = "https://api.cognitive.microsofttranslator.com/translate";
    private const string ApiVersion = "3.0";

    // 1回の通信に載せる量。サービスの上限（1リクエスト 5万文字・1000要素）よりずっと小さくして、課金や遅延を抑える
    private const int MaxCharsPerRequest = 10000;
    private const int MaxItemsPerRequest = 100;
    private const int MaxRetries = 2;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(20);

    private static HttpClient? _http;
    private static HttpClient Http => _http ??= CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler();
        var proxy = App.Settings.Data.ProxyServer?.Trim();   // ブラウザーと同じプロキシ設定を使う（空ならWindowsの設定）
        if (!string.IsNullOrEmpty(proxy))
        {
            try { handler.Proxy = new WebProxy(proxy); handler.UseProxy = true; }
            catch (Exception ex) { Program.LogIgnored("MicrosoftTranslator.CreateClient", ex); }
        }
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };   // 時間切れは CancellationToken で自前で管理する
    }

    public string Name => "Microsoft Translator";
    public bool IsConfigured => TranslatorSecret.Exists && !string.IsNullOrWhiteSpace(TranslatorSecret.Load());

    public async Task<IReadOnlyList<TranslatedText>> TranslateAsync(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct)
    {
        var key = TranslatorSecret.Load();
        if (string.IsNullOrWhiteSpace(key))
            throw new TranslateException(TranslateError.NotConfigured, "APIキーが設定されていません。環境設定の「翻訳」で、Microsoft Translator のAPIキーを入力してください。");
        if (!LanguageCode.IsMatch(to) || (from != null && !LanguageCode.IsMatch(from)))
            throw new TranslateException(TranslateError.BadRequest, "言語の指定が正しくありません。環境設定の「翻訳」を確認してください。");

        var region = (App.Settings.Data.TranslatorRegion ?? "").Trim();
        if (region.Length > 0 && !RegionCode.IsMatch(region))
            throw new TranslateException(TranslateError.BadRequest, "リージョンの指定が正しくありません。環境設定の「翻訳」を確認してください（例: japaneast）。");

        var url = $"{Endpoint}?api-version={ApiVersion}&to={Uri.EscapeDataString(to)}" + (from != null ? "&from=" + Uri.EscapeDataString(from) : "");
        var result = new List<TranslatedText>(texts.Count);

        // 上限を超えないように、いくつかの通信に分ける（順番はそのまま）
        int i = 0;
        while (i < texts.Count)
        {
            int count = 0, chars = 0;
            while (i + count < texts.Count && count < MaxItemsPerRequest
                   && (count == 0 || chars + texts[i + count].Length <= MaxCharsPerRequest))
            {
                chars += texts[i + count].Length;
                count++;
            }
            var batch = new List<string>(count);
            for (int k = 0; k < count; k++) batch.Add(texts[i + k]);
            result.AddRange(await SendAsync(url, key, region, batch, ct));
            i += count;
        }
        return result;
    }

    private static readonly Regex LanguageCode = new(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8}){0,2}$", RegexOptions.Compiled);
    private static readonly Regex RegionCode = new(@"^[A-Za-z0-9\-]{1,40}$", RegexOptions.Compiled);

    private static async Task<List<TranslatedText>> SendAsync(string url, string key, string region, List<string> batch, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(batch.Select(t => new Dictionary<string, string> { ["Text"] = t }).ToArray());

        for (int attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", key);
                if (region.Length > 0) req.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Region", region);
                req.Content = new ByteArrayContent(body);
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

                using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (res.IsSuccessStatusCode)
                {
                    var json = await res.Content.ReadAsStringAsync(timeout.Token);
                    return Parse(json, batch.Count);
                }

                int code = (int)res.StatusCode;
                bool retryable = code == 429 || code == 500 || code == 502 || code == 503 || code == 504;
                if (retryable && attempt < MaxRetries)
                {
                    // Retry-After があれば従う（長すぎるときは待たずにエラーにする）
                    var wait = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1 + attempt);
                    if (wait <= TimeSpan.FromSeconds(5))
                    {
                        await Task.Delay(wait, ct);
                        continue;
                    }
                }
                throw Map(code, await ReadErrorCodeAsync(res, timeout.Token));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }   // 利用者が閉じた
            catch (OperationCanceledException ex)
            {
                if (attempt < MaxRetries) continue;
                throw new TranslateException(TranslateError.Timeout, "翻訳サーバーからの応答がありません（時間切れ）。しばらくしてからもう一度お試しください。", ex);
            }
            catch (HttpRequestException ex)
            {
                // ex.Message にURLは含まれるがキーは含まれない。念のため内容は出さず、種類だけ知らせる
                throw new TranslateException(TranslateError.Network, "翻訳サーバーに接続できません。インターネット接続やプロキシの設定を確認してください。", ex);
            }
        }
    }

    private static List<TranslatedText> Parse(string json, int expected)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != expected) throw new FormatException();
            var list = new List<TranslatedText>(expected);
            foreach (var item in root.EnumerateArray())
            {
                var text = item.GetProperty("translations")[0].GetProperty("text").GetString() ?? "";
                string? lang = item.TryGetProperty("detectedLanguage", out var dl) && dl.TryGetProperty("language", out var l) ? l.GetString() : null;
                list.Add(new TranslatedText(text, lang));
            }
            return list;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new TranslateException(TranslateError.Unknown, "翻訳サーバーから想定外の応答がありました。", ex);
        }
    }

    /// <summary>エラー応答の error.code（数値）だけを取り出す。メッセージ本文は使わない</summary>
    private static async Task<int> ReadErrorCodeAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            return doc.RootElement.GetProperty("error").GetProperty("code").GetInt32();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return 0; }
    }

    private static TranslateException Map(int http, int serviceCode)
    {
        const string TooLong = "翻訳する文章が長すぎます。選択範囲を短くしてください。";
        if (http == 401) return new TranslateException(TranslateError.Unauthorized, "APIキーが正しくないか、無効です。環境設定の「翻訳」でキーとリージョンを確認してください。");
        if (http == 403) return new TranslateException(TranslateError.Forbidden, "このAPIキーでは翻訳できません。無料枠の上限に達した、またはリソースが無効になっている可能性があります。Azureポータルで確認してください。");
        if (http == 429) return new TranslateException(TranslateError.RateLimited, "翻訳の利用制限に達しました。しばらく待ってからもう一度お試しください。");
        if (http == 413) return new TranslateException(TranslateError.TooLarge, TooLong);
        if (http == 400)
        {
            if (serviceCode == 400036 || serviceCode == 400035)
                return new TranslateException(TranslateError.BadRequest, "指定した言語に対応していません。環境設定の「翻訳」で翻訳先の言語を確認してください。");
            if (serviceCode == 400077 || serviceCode == 400078 || serviceCode == 400079)
                return new TranslateException(TranslateError.TooLarge, TooLong);
            return new TranslateException(TranslateError.BadRequest, $"翻訳の要求が受け付けられませんでした（エラー {(serviceCode != 0 ? serviceCode : http)}）。");
        }
        if (http >= 500) return new TranslateException(TranslateError.Server, "翻訳サーバー側で問題が起きています。しばらくしてからもう一度お試しください。");
        return new TranslateException(TranslateError.Unknown, $"翻訳に失敗しました（HTTP {http}）。");
    }
}
