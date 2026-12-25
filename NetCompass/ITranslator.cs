namespace NetCompass;

/// <summary>翻訳に失敗した理由の種類（画面に出すメッセージを決めるのに使う）</summary>
public enum TranslateError
{
    NotConfigured, Blocked, Unauthorized, Forbidden, RateLimited, BadRequest, TooLarge, Network, Timeout, Server, Unknown,
}

/// <summary>翻訳の失敗。Message は利用者にそのまま見せてよい文（APIキーや翻訳した文章は含めない）</summary>
public sealed class TranslateException : Exception
{
    public TranslateError Kind { get; }
    public TranslateException(TranslateError kind, string message, Exception? inner = null) : base(message, inner) { Kind = kind; }
}

/// <summary>翻訳1件分の結果（DetectedLanguage は翻訳元を自動判定したときの言語コード）</summary>
public sealed record TranslatedText(string Text, string? DetectedLanguage);

/// <summary>
/// 翻訳エンジンの共通の形。<see cref="MicrosoftTranslator"/> と <see cref="DeepLTranslator"/>。
/// 別のサービスを足すときはこれを実装して、<see cref="TranslationService.Engine"/> を差し替える。
/// 複数の文をまとめて渡せる（将来のページ全体翻訳でも、そのまま使える）。
/// </summary>
public interface ITranslator
{
    string Name { get; }
    /// <summary>APIキーなど、使うのに必要な設定がそろっているか</summary>
    bool IsConfigured { get; }
    /// <summary>texts と同じ数・同じ順の結果を返す。from が null なら自動判定</summary>
    Task<IReadOnlyList<TranslatedText>> TranslateAsync(IReadOnlyList<string> texts, string? from, string to, CancellationToken ct);
}
