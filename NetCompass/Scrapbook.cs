using System.Net;
using System.Text;

namespace NetCompass;

/// <summary>スクラップブックの1ページ分：そのページに引いたハイライト・貼ったメモ・「あとで読む」への登録をまとめたもの</summary>
public sealed class ScrapPage
{
    /// <summary>ページのキー（MemoStore.PageKey と同じ形式の URL。# 以降は除く）</summary>
    public string Key { get; init; } = "";
    public string Title { get; set; } = "";
    public List<HighlightData> Highlights { get; } = new();
    public List<MemoData> Memos { get; } = new();
    public ReadingItem? ReadLater { get; set; }
    /// <summary>いちばん新しい書き込みの日時（Unix ミリ秒）</summary>
    public long Updated { get; set; }

    public string Host => MemoStore.HostOf(Key) ?? "";
}

/// <summary>一覧への表示と書き出しに含める種類（画面のチェックボックスと同じ）</summary>
public sealed class ScrapOptions
{
    public bool Highlights { get; init; } = true;
    public bool Memos { get; init; } = true;
    public bool ReadLater { get; init; } = true;
}

/// <summary>
/// 「スクラップブック」：ハイライト（HighlightStore）・メモ（MemoStore）・あとで読む（ReadingListStore）を、
/// ページごとにまとめて一覧する。調べものの整理用に Markdown / HTML へ書き出せる。
/// 保存はそれぞれの元のストアのまま（ここは集めて見せるだけで、データを複製しない）
/// </summary>
public static class Scrapbook
{
    // ───────── 集める ─────────

    /// <summary>3つの保存先を、ページごとにまとめる（更新の新しい順）</summary>
    public static List<ScrapPage> Build()
    {
        var pages = new Dictionary<string, ScrapPage>(StringComparer.Ordinal);
        ScrapPage Page(string key)
        {
            if (!pages.TryGetValue(key, out var p)) { p = new ScrapPage { Key = key }; pages[key] = p; }
            return p;
        }

        foreach (var e in HighlightStore.All())
        {
            var p = Page(e.Key);
            p.Highlights.Add(e.Highlight);
            p.Updated = Math.Max(p.Updated, e.Highlight.Created);
        }
        foreach (var e in MemoStore.All())
        {
            var p = Page(e.Key);
            p.Memos.Add(e.Memo);
            p.Updated = Math.Max(p.Updated, e.Memo.Updated);
        }

        // タイトルの控えは、ハイライトかメモがあるページの分だけ残す
        try { PageTitleStore.Prune(pages.Keys.ToHashSet(StringComparer.Ordinal)); }
        catch (Exception ex) { Program.LogIgnored("Scrapbook.Build", ex); }

        foreach (var it in App.ReadingList.Items.ToList())
        {
            var p = Page(MemoStore.PageKey(it.Url) ?? it.Url);
            p.ReadLater = it;
            p.Updated = Math.Max(p.Updated, ToMs(it.Added));
        }

        var history = HistoryTitles();
        foreach (var p in pages.Values)
        {
            p.Title = ResolveTitle(p, history);
            // 並びは書き込んだ順（ハイライトは引いた日時、メモは最後に編集した日時。同じ日時なら保存順のまま）
            var hs = p.Highlights.OrderBy(h => h.Created).ToList();
            p.Highlights.Clear(); p.Highlights.AddRange(hs);
            var ms = p.Memos.OrderBy(m => m.Updated).ToList();
            p.Memos.Clear(); p.Memos.AddRange(ms);
        }

        return pages.Values
            .OrderByDescending(p => p.Updated)
            .ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static Dictionary<string, string> HistoryTitles()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var h in App.History.Items.ToList())   // 新しい順なので、最初に見つかったものが最新
            {
                var k = MemoStore.PageKey(h.Url);
                if (k == null || d.ContainsKey(k)) continue;
                if (IsPlaceholder(h.Title, h.Url)) continue;
                d[k] = h.Title.Trim();
            }
        }
        catch (Exception ex) { Program.LogIgnored("Scrapbook.HistoryTitles", ex); }
        return d;
    }

    private static bool IsPlaceholder(string? title, string url)
        => string.IsNullOrWhiteSpace(title) || title == url || title == UrlHelper.ToDisplay(url);

    /// <summary>タイトルは、覚えておいたもの → あとで読むの登録名 → 履歴 → URL の順に探す</summary>
    private static string ResolveTitle(ScrapPage p, Dictionary<string, string> history)
    {
        var t = PageTitleStore.Get(p.Key);
        if (t != null) return t;
        if (p.ReadLater != null && !IsPlaceholder(p.ReadLater.Title, p.ReadLater.Url)) return p.ReadLater.Title.Trim();
        if (history.TryGetValue(p.Key, out var h)) return h;
        return UrlHelper.ToDisplay(p.Key);
    }

    private static long ToMs(DateTime t)
    {
        try { return new DateTimeOffset(t).ToUnixTimeMilliseconds(); }
        catch (Exception ex) { Program.LogIgnored("Scrapbook.ToMs", ex); return 0; }
    }

    public static string FormatTime(long ms)
    {
        try
        {
            if (ms <= 0 || ms > 253_402_300_799_000) return "";
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("yyyy/MM/dd HH:mm");
        }
        catch (Exception ex) { Program.LogIgnored("Scrapbook.FormatTime", ex); return ""; }
    }

    public static string FormatTime(DateTime t) => FormatTime(ToMs(t));

    /// <summary>指定した種類の書き込みが1つでもあるか</summary>
    public static bool HasContent(ScrapPage p, ScrapOptions o)
        => (o.Highlights && p.Highlights.Count > 0) || (o.Memos && p.Memos.Count > 0) || (o.ReadLater && p.ReadLater != null);

    // ───────── 色 ─────────

    private static (string Back, string Edge) HlColor(string key)
    {
        var c = HighlightStore.Colors.FirstOrDefault(x => x.Key == key);
        return (c.Back ?? "#FFF176", c.Edge ?? "#D9BE00");
    }

    private static (string Back, string Edge) MemoColor(string key)
    {
        var c = MemoStore.Colors.FirstOrDefault(x => x.Key == key);
        return (c.Back ?? "#FFF4B0", c.Edge ?? "#E2C95A");
    }

    private static string HlColorName(string key) => HighlightStore.Colors.FirstOrDefault(x => x.Key == key).Name ?? "";

    /// <summary>Markdown で色を見分けるための印（ハイライトの色。メモの色は区別しない）</summary>
    private static string Mark(string colorKey) => colorKey switch
    {
        "yellow" => "\U0001F7E1",   // 🟡
        "green" => "\U0001F7E2",    // 🟢
        "blue" => "\U0001F535",     // 🔵
        "pink" => "\U0001FA77",     // 🩷
        "orange" => "\U0001F7E0",   // 🟠
        "purple" => "\U0001F7E3",   // 🟣
        _ => "\u26AA",              // ⚪
    };

    private const string MemoMark = "\U0001F4DD";    // 📝
    private const string LaterMark = "\U0001F4D6";   // 📖

    // ───────── まとめの文 ─────────

    private static string Summary(IReadOnlyList<ScrapPage> pages, ScrapOptions o)
    {
        var parts = new List<string> { $"{pages.Count} ページ" };
        if (o.Highlights) parts.Add($"ハイライト {pages.Sum(p => p.Highlights.Count)} 件");
        if (o.Memos) parts.Add($"メモ {pages.Sum(p => p.Memos.Count)} 枚");
        if (o.ReadLater) parts.Add($"あとで読む {pages.Count(p => p.ReadLater != null)} 件");
        return string.Join(" ・ ", parts);
    }

    private static string PageCounts(ScrapPage p, ScrapOptions o)
    {
        var parts = new List<string>();
        if (o.Highlights && p.Highlights.Count > 0) parts.Add($"ハイライト {p.Highlights.Count}");
        if (o.Memos && p.Memos.Count > 0) parts.Add($"メモ {p.Memos.Count}");
        if (o.ReadLater && p.ReadLater != null) parts.Add(p.ReadLater.Read ? "あとで読む(既読)" : "あとで読む(未読)");
        return string.Join(" ・ ", parts);
    }

    private static string LaterText(ReadingItem r)
        => (r.Read ? "既読" : "未読") + $"（{FormatTime(r.Added)} 追加）";

    // ───────── Markdown ─────────

    /// <summary>Markdown にする。ページごとに見出しを付け、ハイライト・メモ・あとで読むを並べる。ページ側の文字は、HTML として解釈されないように「&lt;」だけ無効にしてある</summary>
    public static string ToMarkdown(IReadOnlyList<ScrapPage> pages, ScrapOptions o, DateTime now)
    {
        var list = pages.Where(p => HasContent(p, o)).ToList();
        var sb = new StringBuilder();
        sb.Append("# スクラップブック\n\n");
        sb.Append("書き出し日時: ").Append(now.ToString("yyyy/MM/dd HH:mm")).Append("  \n");
        sb.Append(Summary(list, o)).Append("\n\n");

        foreach (var p in list)
        {
            sb.Append("---\n\n");
            var title = MdLinkText(p.Title);
            if (ReadingListStore.IsSupported(p.Key))
                sb.Append("## [").Append(title).Append("](").Append(MdUrl(p.Key)).Append(")\n\n");
            else
                sb.Append("## ").Append(title).Append("\n\n");

            var meta = new List<string>();
            if (p.Host.Length > 0) meta.Add(p.Host);
            if (p.Updated > 0) meta.Add("更新 " + FormatTime(p.Updated));
            if (meta.Count > 0) sb.Append(MdEsc(string.Join(" ・ ", meta))).Append("\n\n");

            if (o.ReadLater && p.ReadLater != null)
                sb.Append(LaterMark).Append(" あとで読む: ").Append(LaterText(p.ReadLater)).Append("\n\n");

            if (o.Highlights && p.Highlights.Count > 0)
            {
                sb.Append("**ハイライト（").Append(p.Highlights.Count).Append("）**\n\n");
                foreach (var h in p.Highlights)
                    sb.Append("- ").Append(Mark(h.Color)).Append(' ').Append(MdEsc(OneLine(h.Text))).Append('\n');
                sb.Append('\n');
            }

            if (o.Memos && p.Memos.Count > 0)
            {
                sb.Append("**メモ（").Append(p.Memos.Count).Append("）**\n\n");
                foreach (var m in p.Memos) AppendMemo(sb, m.Text);
                sb.Append('\n');
            }
        }
        return sb.ToString();
    }

    private static void AppendMemo(StringBuilder sb, string? text)
    {
        var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n').Split('\n');
        if (lines.All(l => l.Trim().Length == 0))
        {
            sb.Append("- ").Append(MemoMark).Append(" (空のメモ)\n");
            return;
        }
        for (int i = 0; i < lines.Length; i++)
        {
            var l = MdEsc(lines[i].TrimEnd());
            if (i == 0) sb.Append("- ").Append(MemoMark).Append(' ').Append(l);
            else if (l.Length > 0) sb.Append("  ").Append(l);
            bool nextHasText = i + 1 < lines.Length && lines[i + 1].Trim().Length > 0;
            if (l.Length > 0 && nextHasText) sb.Append("  ");   // 行末の空白2つ＝改行を保つ
            sb.Append('\n');
        }
    }

    private static string OneLine(string? s)
        => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s+", " ").Trim();

    private static string MdEsc(string s) => s.Replace("<", "\\<");

    private static string MdLinkText(string s)
        => OneLine(s).Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]").Replace("<", "\\<");

    private static string MdUrl(string url)
        => url.Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29").Replace("<", "%3C").Replace(">", "%3E");

    // ───────── HTML ─────────

    private const string HtmlCss = """
:root{color-scheme:light dark;--bg:#fff;--fg:#1f2430;--sub:#667085;--line:#d9dee8;--card:#f6f8fc;--link:#1a56c4}
@media (prefers-color-scheme:dark){:root{--bg:#171a21;--fg:#e4e8f0;--sub:#9aa4b5;--line:#2f3544;--card:#1f2430;--link:#8ab4ff}}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--fg);font:15px/1.7 "Segoe UI","Yu Gothic UI","Meiryo",sans-serif}
main{max-width:860px;margin:0 auto;padding:28px 20px 80px}
h1{font-size:1.6rem;margin:0 0 4px}
a{color:var(--link)}
.sum{color:var(--sub);margin:0 0 20px}
nav.toc{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:10px 18px;margin-bottom:28px}
nav.toc ol{margin:6px 0;padding-left:24px}
nav.toc .n{color:var(--sub);font-size:.85em;margin-left:8px}
section.page{border-top:1px solid var(--line);padding-top:18px;margin-top:26px}
section.page h2{font-size:1.15rem;margin:0 0 2px;overflow-wrap:anywhere;break-after:avoid}
.meta{color:var(--sub);font-size:.85em;margin:0 0 10px;overflow-wrap:anywhere}
h3{font-size:.9rem;color:var(--sub);margin:16px 0 6px}
.later{margin:8px 0}
blockquote.hl{margin:6px 0;padding:6px 12px;border-left:5px solid var(--e);background:var(--b);color:#1f2430;border-radius:0 6px 6px 0;overflow-wrap:anywhere}
.memo{margin:8px 0;padding:8px 12px;border:1px solid var(--e);background:var(--b);color:#1f2430;border-radius:6px;white-space:pre-wrap;overflow-wrap:anywhere}
.t{display:block;color:#555;font-size:.75em;white-space:normal}
@media print{body{background:#fff;color:#000}a{color:inherit}}
""";

    /// <summary>MetroUI テーマで書き出すときの追加 CSS（角丸なし・アクセント色・Segoe UI の細い見出し）</summary>
    private static string MetroHtmlCss()
    {
        if (ThemeManager.CurrentAccent is not { } accent) return "";
        return "\n@media screen and (prefers-color-scheme:light){:root{--line:#d4d4d4;--card:#f2f2f2;--sub:#666;--fg:#222;--link:#" + accent + "}h1,h2,h2 a{color:#" + accent + "}}"
            + "\nh1,h2{font-family:\"Segoe UI Light\",\"Segoe UI\",\"Yu Gothic UI Light\",sans-serif;font-weight:300}"
            + "\nnav.toc,blockquote.hl,.memo{border-radius:0}"
            + "\nnav.toc{border:0;border-top:4px solid #" + accent + "}";
    }

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>1つのファイルで完結する HTML にする（外部の読み込みなし。ダーク／ライトはブラウザの設定に合わせる）</summary>
    public static string ToHtml(IReadOnlyList<ScrapPage> pages, ScrapOptions o, DateTime now)
    {
        var list = pages.Where(p => HasContent(p, o)).ToList();
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"ja\">\n<head>\n<meta charset=\"utf-8\">\n");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">\n");
        sb.Append("<meta name=\"color-scheme\" content=\"light dark\">\n");
        sb.Append("<title>スクラップブック</title>\n<style>\n").Append(HtmlCss).Append(MetroHtmlCss()).Append("\n</style>\n</head>\n<body>\n<main>\n");
        sb.Append("<h1>スクラップブック</h1>\n");
        sb.Append("<p class=\"sum\">書き出し日時: ").Append(H(now.ToString("yyyy/MM/dd HH:mm")))
          .Append(" ・ ").Append(H(Summary(list, o))).Append("</p>\n");

        if (list.Count > 1)
        {
            sb.Append("<nav class=\"toc\"><strong>ページ一覧</strong>\n<ol>\n");
            for (int i = 0; i < list.Count; i++)
                sb.Append("<li><a href=\"#p").Append(i + 1).Append("\">").Append(H(OneLine(list[i].Title))).Append("</a>")
                  .Append("<span class=\"n\">").Append(H(PageCounts(list[i], o))).Append("</span></li>\n");
            sb.Append("</ol>\n</nav>\n");
        }

        for (int i = 0; i < list.Count; i++)
        {
            var p = list[i];
            sb.Append("<section class=\"page\" id=\"p").Append(i + 1).Append("\">\n");
            sb.Append("<h2>");
            if (ReadingListStore.IsSupported(p.Key))
                sb.Append("<a href=\"").Append(H(p.Key)).Append("\" rel=\"noopener noreferrer\">").Append(H(OneLine(p.Title))).Append("</a>");
            else
                sb.Append(H(OneLine(p.Title)));
            sb.Append("</h2>\n");

            var meta = new List<string>();
            if (p.Host.Length > 0) meta.Add(p.Host);
            if (p.Updated > 0) meta.Add("更新 " + FormatTime(p.Updated));
            if (meta.Count > 0) sb.Append("<p class=\"meta\">").Append(H(string.Join(" ・ ", meta))).Append("</p>\n");

            if (o.ReadLater && p.ReadLater != null)
                sb.Append("<p class=\"later\">").Append(LaterMark).Append(" あとで読む: ").Append(H(LaterText(p.ReadLater))).Append("</p>\n");

            if (o.Highlights && p.Highlights.Count > 0)
            {
                sb.Append("<h3>ハイライト（").Append(p.Highlights.Count).Append("）</h3>\n");
                foreach (var h in p.Highlights)
                {
                    var (back, edge) = HlColor(h.Color);
                    sb.Append("<blockquote class=\"hl\" style=\"--b:").Append(H(back)).Append(";--e:").Append(H(edge)).Append("\" title=\"")
                      .Append(H(HlColorName(h.Color))).Append("\">").Append(H(OneLine(h.Text)));
                    var t = FormatTime(h.Created);
                    if (t.Length > 0) sb.Append("<span class=\"t\">").Append(H(t)).Append("</span>");
                    sb.Append("</blockquote>\n");
                }
            }

            if (o.Memos && p.Memos.Count > 0)
            {
                sb.Append("<h3>メモ（").Append(p.Memos.Count).Append("）</h3>\n");
                foreach (var m in p.Memos)
                {
                    var (back, edge) = MemoColor(m.Color);
                    var text = (m.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
                    sb.Append("<div class=\"memo\" style=\"--b:").Append(H(back)).Append(";--e:").Append(H(edge)).Append("\">")
                      .Append(text.Length == 0 ? "(空のメモ)" : H(text));
                    var t = FormatTime(m.Updated);
                    if (t.Length > 0) sb.Append("<span class=\"t\">").Append(H(t)).Append("</span>");
                    sb.Append("</div>\n");
                }
            }
            sb.Append("</section>\n");
        }

        sb.Append("</main>\n</body>\n</html>\n");
        return sb.ToString();
    }
}
