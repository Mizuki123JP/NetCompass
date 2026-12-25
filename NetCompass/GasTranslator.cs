using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace NetCompass;

/// <summary>
/// 利用者自身の Google Apps Script（GasTranslate.gs）を呼ぶ翻訳。
/// 「APIキー」の欄には「ウェブアプリのURL#合言葉」を入れる（DPAPIで暗号化して保存される）。
/// 利用回数を無駄にしないよう、失敗しても自動では送り直さない。
/// </summary>
public sealed class GasTranslator : ITranslator
{
    private const int MaxItemsPerRequest = 40;
    private const int MaxCharsPerRequest = 5000;
    private static HttpClient? _http;
    private static HttpClient Http => _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(90) };

    public string Name => "Google（GAS）";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(TranslatorSecret.Load());

    public async Task<IReadOnlyList<TranslatedText>> TranslateAsync(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct)
    {
        var parts = (TranslatorSecret.Load() ?? "").Split('#', 2);
        var url = parts[0].Trim();
        if (parts.Length != 2 || !url.StartsWith("https://script.google.com/", StringComparison.Ordinal) || !url.EndsWith("/exec", StringComparison.Ordinal))
            throw new TranslateException(TranslateError.NotConfigured, "環境設定の「翻訳」のキー欄に「ウェブアプリのURL#合言葉」の形で入力してください。");
        var target = to switch { "zh-Hans" => "zh-CN", "zh-Hant" => "zh-TW", _ => to };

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
            var body = JsonSerializer.Serialize(new { token = parts[1].Trim(), texts = batch, target });
            result.AddRange(await SendAsync(url, body, batch.Count, ct));
        }
        return result;
    }

    private static async Task<List<TranslatedText>> SendAsync(string url, string body, int expected, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var res = await Http.PostAsync(url, content, ct);   // 転送先は自動でたどる
            if (!res.IsSuccessStatusCode)
                throw new TranslateException(TranslateError.Server, $"Apps Script の呼び出しに失敗しました（HTTP {(int)res.StatusCode}）。URLと公開設定を確認してください。");
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("error", out var error))
                throw error.GetString() switch
                {
                    "token" => new TranslateException(TranslateError.Unauthorized, "合言葉が一致しません。"),
                    "setup" => new TranslateException(TranslateError.NotConfigured, "スクリプトの合言葉（TOKEN）を16文字以上に書き換えて、デプロイし直してください。"),
                    "quota" => new TranslateException(TranslateError.RateLimited, "Google の利用上限に達しました。時間をおいてお試しください。"),
                    _ => new TranslateException(TranslateError.Server, "Apps Script 側で翻訳に失敗しました。"),
                };
            var list = doc.RootElement.GetProperty("texts").EnumerateArray()
                .Select(t => new TranslatedText(t.GetString() ?? "", null)).ToList();
            if (list.Count != expected) throw new FormatException();
            return list;
        }
        catch (Exception ex) when (ex is not TranslateException && !ct.IsCancellationRequested)
        {
            if (ex is OperationCanceledException) throw new TranslateException(TranslateError.Timeout, "翻訳が時間切れになりました。", ex);
            if (ex is HttpRequestException) throw new TranslateException(TranslateError.Network, "翻訳サーバーに接続できません。", ex);
            throw new TranslateException(TranslateError.Unknown, "想定外の応答です。デプロイの「アクセスできるユーザー」が「全員」か確認してください。", ex);
        }
    }
}
