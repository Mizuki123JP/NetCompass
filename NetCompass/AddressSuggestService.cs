namespace NetCompass;

/// <summary>アドレスバーの候補1件分</summary>
/// <param name="Url">選んだときに移動する先（検索候補のときは、検索結果のURL）</param>
/// <param name="Title">1行目に出す名前</param>
/// <param name="Kind">右端の種類（お気に入り / 履歴 / 人気サイト / 検索候補）</param>
/// <param name="Shown">2行目（青文字）に出す文字。省略するとURLを読みやすくしたもの</param>
/// <param name="FillText">↑↓で選んだとき、アドレス欄に入れる文字。省略すると Display と同じ</param>
public record AddressSuggestion(string Url, string Title, string Kind, string? Shown = null, string? FillText = null)
{
    public string Display => Shown ?? UrlHelper.ToDisplay(Url);
    public string Fill => FillText ?? Display;
    public bool IsSearch { get; init; }
}

/// <summary>
/// アドレスバーの入力補完。
/// ・お気に入り / 閲覧履歴 / 開いているタブ / よく使われるサイトの一覧（PopularSites）から候補を探す（通信なし）
/// ・入力中の文字の続きを自動で補う「インライン補完」（例: "https://go" → "https://google.com" の「ogle.com」が選択状態で出る）
/// ・検索候補（検索エンジンから取得）は MainWindow が非同期で取得して、Compose で後ろに足す
/// </summary>
public static class AddressSuggestService
{
    private const int MaxLocal = 7;
    private const int MaxSearchRows = 5;

    private static readonly Dictionary<string, string> PopularTitleByHost = BuildPopularMap();

    private static Dictionary<string, string> BuildPopularMap()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (url, title) in PopularSites.All) d[HostOf(Strip(url))] = title;
        return d;
    }

    private record Cand(AddressSuggestion S, int Score, bool Prefix, string Key);

    /// <param name="typed">アドレス欄に入力された文字</param>
    /// <param name="openTabs">いま開いているタブ（URL, タイトル）。省略可</param>
    /// <param name="inline">自動で補う続きの文字を含めた全文。補えないときは null</param>
    public static List<AddressSuggestion> Query(string typed, IEnumerable<(string Url, string Title)>? openTabs, out string? inline)
    {
        inline = null;
        var q = typed.Trim();
        var result = new List<AddressSuggestion>();
        if (q.Length == 0) return result;

        string qn = Strip(q);
        if (qn.Length == 0) return result;
        var tokens = qn.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool single = tokens.Length == 1;

        // 履歴から、ページごとの訪問回数・サイト（ホスト）ごとの訪問回数を数える
        var visits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hostVisits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hostTop = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // ホスト → トップページのURL（いちばん新しい履歴のもの）
        foreach (var h in App.History.Items)
        {
            string k = Strip(h.Url);
            visits[k] = visits.TryGetValue(k, out var n) ? n + 1 : 1;
            string host = HostOf(k);
            hostVisits[host] = hostVisits.TryGetValue(host, out var hn) ? hn + 1 : 1;
            if (!hostTop.ContainsKey(host) && TopUrl(h.Url) is string top) hostTop[host] = top;
        }

        var best = new Dictionary<string, Cand>(StringComparer.OrdinalIgnoreCase);

        void Consider(string url, string? title, string kind, int bonus)
        {
            if (string.IsNullOrWhiteSpace(url) || !IsWebUrl(url)) return;
            string key = Strip(url);
            if (key.Length == 0) return;
            string host = HostOf(key);
            string t = title ?? "";

            bool hostPrefix = single && host.StartsWith(qn, StringComparison.OrdinalIgnoreCase);
            bool keyPrefix = single && key.StartsWith(qn, StringComparison.OrdinalIgnoreCase);
            // 「mail」→ mail.google.com / 「google」→ www.google.com のように、ドットで区切った途中の語の先頭
            bool labelPrefix = single && !keyPrefix
                && host.Split('.').Any(l => l.StartsWith(qn, StringComparison.OrdinalIgnoreCase));

            int score;
            bool prefix = hostPrefix || keyPrefix;
            if (hostPrefix) score = 1000;
            else if (keyPrefix) score = 900;
            else if (labelPrefix) score = 650;
            else if (tokens.All(x => key.Contains(x, StringComparison.OrdinalIgnoreCase))) score = 400;
            else if (tokens.All(x => key.Contains(x, StringComparison.OrdinalIgnoreCase)
                                  || t.Contains(x, StringComparison.OrdinalIgnoreCase))) score = 250;
            else return;

            score += bonus;
            if (key == host) score += 120;                        // サイトのトップページを優先
            if (visits.TryGetValue(key, out var v)) score += Math.Min(v, 50) * 3;
            if (key == host && hostVisits.TryGetValue(host, out var hv)) score += Math.Min(hv, 100) * 2;
            score -= key.Length / 4;                              // 短い（トップページに近い）ものを優先

            if (best.TryGetValue(key, out var old) && old.Score >= score) return;
            best[key] = new Cand(new AddressSuggestion(url, string.IsNullOrWhiteSpace(t) ? key : t, kind), score, prefix, key);
        }

        foreach (var f in App.Favorites.Items) Consider(f.Url, f.Title, "お気に入り", 200);
        if (openTabs != null)
            foreach (var (url, title) in openTabs) Consider(url, title, "開いているタブ", 120);
        foreach (var h in App.History.Items) Consider(h.Url, h.Title, "履歴", 0);
        // 履歴にあるサイトのトップページ（深いページしか見ていなくても、サイト名だけで補完できるように）
        foreach (var (host, top) in hostTop)
            Consider(top, PopularTitleByHost.TryGetValue(host, out var pt) ? pt : host, "履歴", 40);
        foreach (var (url, title) in PopularSites.All) Consider(url, title, "人気サイト", -60);

        var ordered = best.Values.OrderByDescending(x => x.Score).ToList();
        foreach (var x in ordered.Take(MaxLocal)) result.Add(x.S);

        // インライン補完：先頭が一致する中でいちばん点数の高いものの続きを補う
        if (single)
        {
            var top = ordered.FirstOrDefault(x => x.Prefix);
            if (top != null)
            {
                string key = top.Key;
                string host = HostOf(key);
                if (!qn.Contains('/') && host.StartsWith(qn, StringComparison.OrdinalIgnoreCase))
                    inline = q + host.Substring(qn.Length);          // ドメインまで補う
                else if (key.StartsWith(qn, StringComparison.OrdinalIgnoreCase))
                    inline = q + key.Substring(qn.Length);           // パスの途中まで補う
                if (inline != null && string.Equals(inline, q, StringComparison.Ordinal)) inline = null;
            }
        }
        return result;
    }

    /// <summary>この入力に、検索候補（検索エンジンの候補・「○○を検索」）を出すか（URLらしい入力には出さない）</summary>
    public static bool WantsSearchRows(string typed)
    {
        var q = typed.Trim();
        if (q.Length == 0) return false;
        if (q.Contains("://") || q.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || q.StartsWith("netcompass:", StringComparison.OrdinalIgnoreCase)
            || q.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return false;
        // 空白が無くて「/」を含む（example.com/path）ものはURL
        if (!q.Contains(' ') && q.Contains('/')) return false;
        return true;
    }

    /// <summary>手元の候補（Query の結果）に、検索の候補を足して、表示する一覧にする</summary>
    public static List<AddressSuggestion> Compose(string typed, List<AddressSuggestion> local,
        IEnumerable<string>? phrases, string engineName, string searchTemplate)
    {
        var list = new List<AddressSuggestion>(local);
        if (!WantsSearchRows(typed)) return list;

        var q = typed.Trim();
        string label = engineName + "で検索";
        AddressSuggestion Row(string text) => new(
            searchTemplate.Replace("{q}", Uri.EscapeDataString(text)), text, "検索候補", label, text) { IsSearch = true };

        // 手元の候補が多いときは、検索の行が見えなくならないように少し減らす
        if (list.Count > MaxLocal - 2) list = list.Take(MaxLocal - 2).ToList();

        list.Add(Row(q));
        int n = 0;
        if (phrases != null)
            foreach (var p in phrases)
            {
                if (string.IsNullOrWhiteSpace(p) || string.Equals(p.Trim(), q, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(Row(p.Trim()));
                if (++n >= MaxSearchRows) break;
            }
        return list;
    }

    private static string? TopUrl(string url)
    {
        try
        {
            var u = new Uri(url);
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
            return u.GetLeftPart(UriPartial.Authority) + "/";
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("AddressSuggestService.TopUrl", ignoredEx1); return null; }
    }

    private static string HostOf(string key) => key.Split('/', '?', '#')[0];

    private static bool IsWebUrl(string url)
        => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    /// <summary>比較用：スキームと先頭の www. と末尾の / を取り除く</summary>
    private static string Strip(string s)
    {
        s = s.Trim();
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8);
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7);
        else if (s.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) s = s.Substring(8);
        if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) s = s.Substring(4);
        return s.TrimEnd('/');
    }
}
