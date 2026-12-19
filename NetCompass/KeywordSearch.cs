using System.Text;

namespace NetCompass;

/// <summary>
/// 検索キーワード（ショートカット）。アドレスバーに「y 猫」のように「キーワード 空白 検索語」と入れると、
/// 登録したサイトの検索結果を開く（キーワードと URL の対応は、環境設定の「検索キーワード」に1行に1つ書く）。
/// 書式: <c>キーワード URL</c>（URL の検索語の位置に {q} と書く）。例: <c>y https://www.youtube.com/results?search_query={q}</c>
/// </summary>
public static class KeywordSearch
{
    public const int MaxEntries = 100;
    private const int MaxKeywordLength = 20;

    /// <summary>キーワードに一致した結果</summary>
    /// <param name="Url">開く先（検索語を埋め込み済み）</param>
    /// <param name="Host">候補に出す、検索先のサイト名（ホスト名）</param>
    /// <param name="Query">検索語</param>
    public sealed record Match(string Url, string Host, string Query);

    /// <summary>全角/半角・大文字小文字の違いを区別しないための正規化</summary>
    private static string Fold(string s) => s.Normalize(NormalizationForm.FormKC).ToLowerInvariant();

    /// <summary>1行（「キーワード URL」）を読む。形式が正しくなければ null</summary>
    public static (string Keyword, string Template)? ParseLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        line = line.Trim();
        int i = 0;
        while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
        if (i == 0 || i >= line.Length) return null;

        var key = line[..i];
        var template = line[i..].Trim();
        // http: や C:\ のような、アドレスの書き出しと紛らわしいキーワードは使えない
        if (key.Length > MaxKeywordLength || key.IndexOfAny(new[] { ':', '/', '\\', '?', '#' }) >= 0) return null;
        if (!template.Contains("{q}")) return null;
        if (!Uri.TryCreate(template.Replace("{q}", "q"), UriKind.Absolute, out var u)
            || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return null;
        return (key, template);
    }

    /// <summary>入力が「登録したキーワード 空白 検索語」ならその検索先を返す（一致しなければ null）。キーワードだけで検索語が無いときも null</summary>
    public static Match? TryMatch(string? input, IEnumerable<string>? lines)
    {
        if (lines == null || string.IsNullOrWhiteSpace(input)) return null;
        var text = input.Trim();
        int i = 0;
        while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
        if (i == 0 || i >= text.Length) return null;     // 空白が無い＝ふつうのアドレスや検索語

        var word = Fold(text[..i]);
        var query = text[i..].Trim();                   // 全角の空白も区切りとして扱う
        if (query.Length == 0) return null;

        foreach (var line in lines)
        {
            if (ParseLine(line) is not { } p || Fold(p.Keyword) != word) continue;
            var url = p.Template.Replace("{q}", Uri.EscapeDataString(query));
            var host = Uri.TryCreate(p.Template.Replace("{q}", "q"), UriKind.Absolute, out var u) ? u.Host : p.Template;
            return new Match(url, host, query);
        }
        return null;
    }

    /// <summary>設定に保存する前に、形式が正しい行だけを残す（前後の空白を除き、最大 <see cref="MaxEntries"/> 行）</summary>
    public static List<string> Clean(IEnumerable<string>? lines)
        => (lines ?? Enumerable.Empty<string>())
            .Select(l => (l ?? "").Trim())
            .Where(l => ParseLine(l) != null)
            .Take(MaxEntries)
            .ToList();
}
