namespace NetCompass;

/// <summary>翻訳先として選べる言語（Microsoft Translator の言語コード）</summary>
public static class TranslationLanguages
{
    public static readonly (string Code, string Name)[] All =
    {
        ("ja", "日本語"), ("en", "英語"), ("zh-Hans", "中国語（簡体字）"), ("zh-Hant", "中国語（繁体字）"), ("ko", "韓国語"),
        ("fr", "フランス語"), ("de", "ドイツ語"), ("es", "スペイン語"), ("it", "イタリア語"), ("pt", "ポルトガル語"),
        ("ru", "ロシア語"), ("th", "タイ語"), ("vi", "ベトナム語"), ("id", "インドネシア語"), ("ar", "アラビア語"),
        ("hi", "ヒンディー語"), ("tr", "トルコ語"), ("nl", "オランダ語"), ("pl", "ポーランド語"), ("uk", "ウクライナ語"),
    };

    public static bool IsKnown(string? code) => All.Any(l => l.Code == code);

    /// <summary>言語コードの表示名（一覧に無い検出結果は、コードをそのまま返す）</summary>
    public static string NameOf(string? code)
    {
        if (string.IsNullOrEmpty(code)) return "";
        var hit = All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
        return hit.Name ?? code;
    }
}

public sealed record TranslationResult(string Text, string? DetectedLanguage, bool FromCache, bool Truncated);

/// <summary>
/// 翻訳の窓口。キャッシュ・文章の分割・翻訳エンジンの呼び出しをまとめる。
/// ページのURLや入力内容は、ここから先（翻訳エンジン）へは渡さない。
/// </summary>
public static class TranslationService
{
    /// <summary>いま使う翻訳エンジン（別のエンジンを足したら、ここを切り替える）</summary>
    private static readonly ITranslator Microsoft = new MicrosoftTranslator(), DeepL = new DeepLTranslator(), Gas = new GasTranslator();
    public static ITranslator Engine => App.Settings.Data.TranslatorEngine switch { "deepl" => DeepL, "gas" => Gas, _ => Microsoft };

    /// <summary>1回に翻訳する選択範囲の最大の文字数（これを超えた分は送らない）</summary>
    public const int MaxSelectionChars = 5000;
    private const int ChunkChars = 1500;

    private static readonly TranslationCache Cache = new(300);

    /// <summary>
    /// 文章を翻訳する。Stealth ウィンドウ・認証や決済のページでは、ここでも必ず拒否する
    /// （メニュー側の判定とは別の、通信の直前の最後の砦。今後の翻訳の経路もここを通すこと）。
    /// pageUrl はこの判定にだけ使い、通信には含めない。
    /// </summary>
    public static async Task<TranslationResult> TranslateAsync(string text, bool stealth, string? pageUrl, CancellationToken ct)
    {
        var block = TranslationGuard.BlockReason(stealth, pageUrl);
        if (block != null) throw new TranslateException(TranslateError.Blocked, block);

        text = (text ?? "").Trim();
        if (text.Length == 0) throw new TranslateException(TranslateError.BadRequest, "翻訳する文章がありません。");
        bool truncated = text.Length > MaxSelectionChars;
        if (truncated) text = SafeCut(text, MaxSelectionChars);

        var engine = Engine;
        if (!engine.IsConfigured)
            throw new TranslateException(TranslateError.NotConfigured, $"APIキーが設定されていません。環境設定の「翻訳」で、{engine.Name} のAPIキーを入力してください。");

        var target = App.Settings.Data.TranslateTarget;
        var cacheKey = engine.Name + "|" + target + "|" + text;
        if (Cache.TryGet(cacheKey, out var hit)) return new TranslationResult(hit.Text, hit.DetectedLanguage, true, truncated);

        var chunks = TextChunker.Split(text, ChunkChars);
        var res = await engine.TranslateAsync(chunks, null, target, ct);   // 翻訳元は自動判定
        var joined = string.Concat(res.Select(r => r.Text));
        var lang = res.Select(r => r.DetectedLanguage).FirstOrDefault(l => !string.IsNullOrEmpty(l));
        Cache.Set(cacheKey, new TranslatedText(joined, lang));
        return new TranslationResult(joined, lang, false, truncated);
    }

    /// <summary>ページ全体翻訳で一度に扱える文の数の上限</summary>
    public const int MaxPageItems = 2000;

    /// <summary>
    /// 複数の文をまとめて翻訳する（ページ全体翻訳用。texts と同じ順・同じ数で返す）。同じ文は1回だけ送り、キャッシュも使う。
    /// 1文ずつの安全確認（Stealth・URL）は <see cref="TranslateAsync"/> と同じ。
    /// </summary>
    public static async Task<(string[] Texts, string? DetectedLanguage)> TranslateManyAsync(
        IReadOnlyList<string> texts, bool stealth, string? pageUrl, CancellationToken ct)
    {
        var block = TranslationGuard.BlockReason(stealth, pageUrl);
        if (block != null) throw new TranslateException(TranslateError.Blocked, block);
        if (texts.Count == 0) return (Array.Empty<string>(), null);
        if (texts.Count > MaxPageItems) throw new TranslateException(TranslateError.TooLarge, "翻訳する文章が多すぎます。");

        var engine = Engine;
        if (!engine.IsConfigured)
            throw new TranslateException(TranslateError.NotConfigured, $"APIキーが設定されていません。環境設定の「翻訳」で、{engine.Name} のAPIキーを入力してください。");

        var target = App.Settings.Data.TranslateTarget;
        var result = new string[texts.Count];
        var pending = new Dictionary<string, List<int>>();   // まだ翻訳していない文 → それが出てくる位置
        string? detected = null;
        for (int i = 0; i < texts.Count; i++)
        {
            var t = texts[i] ?? "";
            if (t.Length > MaxSelectionChars) t = SafeCut(t, MaxSelectionChars);
            if (Cache.TryGet(engine.Name + "|" + target + "|" + t, out var hit)) { result[i] = hit.Text; detected ??= hit.DetectedLanguage; }
            else
            {
                if (!pending.TryGetValue(t, out var list)) pending[t] = list = new List<int>();
                list.Add(i);
            }
        }
        if (pending.Count > 0)
        {
            var uniq = pending.Keys.ToList();
            var res = await engine.TranslateAsync(uniq, null, target, ct);   // 翻訳元は自動判定。複数回の通信への分割はエンジン側
            for (int j = 0; j < uniq.Count; j++)
            {
                Cache.Set(engine.Name + "|" + target + "|" + uniq[j], res[j]);
                foreach (var idx in pending[uniq[j]]) result[idx] = res[j].Text;
                detected ??= res[j].DetectedLanguage;
            }
        }
        return (result, detected);
    }

    /// <summary>キャッシュを空にする（翻訳先やキーを変えたとき）</summary>
    public static void ClearCache() => Cache.Clear();

    private static string SafeCut(string s, int max)
    {
        if (s.Length <= max) return s;
        if (char.IsHighSurrogate(s[max - 1])) max--;
        return s.Substring(0, max);
    }
}

/// <summary>メモリ上だけの小さなキャッシュ（古いものから捨てる）。ディスクには書かない</summary>
internal sealed class TranslationCache
{
    private readonly int _max;
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, TranslatedText Value)>> _map = new();
    private readonly LinkedList<(string Key, TranslatedText Value)> _order = new();

    public TranslationCache(int max) { _max = max; }

    public bool TryGet(string key, out TranslatedText value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node); _order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = null!;
        return false;
    }

    public void Set(string key, TranslatedText value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var old)) { _order.Remove(old); _map.Remove(key); }
            _map[key] = _order.AddFirst((key, value));
            while (_map.Count > _max && _order.Last != null)
            {
                _map.Remove(_order.Last.Value.Key);
                _order.RemoveLast();
            }
        }
    }

    public void Clear() { lock (_gate) { _map.Clear(); _order.Clear(); } }
}

/// <summary>長い文章を、文の切れ目を選んで一定の長さ以下に分ける（つなげると元の文章に戻る）</summary>
internal static class TextChunker
{
    public static List<string> Split(string text, int max)
    {
        var list = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            if (text.Length - i <= max) { list.Add(text.Substring(i)); break; }
            int cut = FindCut(text, i, i + max);
            list.Add(text.Substring(i, cut - i));
            i = cut;
        }
        return list;
    }

    private static readonly string[] Breaks = { "\n", "。．.!?！？", " 　、,，" };

    private static int FindCut(string t, int start, int end)
    {
        int lowest = start + (end - start) / 2;   // 短すぎる切れ端にならないよう、後ろ半分で探す
        foreach (var set in Breaks)
            for (int k = end - 1; k >= lowest; k--)
                if (set.IndexOf(t[k]) >= 0) return k + 1;
        if (char.IsHighSurrogate(t[end - 1])) end--;   // サロゲートペアを割らない
        return end;
    }
}
