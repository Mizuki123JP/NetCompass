using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>ブックマークの HTML ファイル（Chrome / Edge / Firefox などが使う Netscape 形式）の読み書き</summary>
public static class BookmarkIO
{
    /// <summary>
    /// folders は空のフォルダーも書き出すための一覧（省略可）。
    /// 最上位のお気に入りは、ファイルの最上位にそのまま書く（読み込むと最上位＝リンクバーに戻る）
    /// </summary>
    public static void Export(string path,
        IEnumerable<(string Title, string Url, byte[]? Icon, string? Folder)> items,
        IEnumerable<string>? folders = null)
    {
        var all = items.ToList();

        // 親フォルダーも含めた、書き出すフォルダーの一覧（渡された順を保つ）
        var folderList = new List<string>();
        void AddFolder(string? p)
        {
            p = FavPath.Normalize(p);
            if (p == null) return;
            string cur = "";
            foreach (var part in p.Split(FavPath.Sep))
            {
                cur = cur.Length == 0 ? part : cur + FavPath.Sep + part;
                if (!folderList.Contains(cur)) folderList.Add(cur);
            }
        }
        if (folders != null) foreach (var f in folders) AddFolder(f);
        foreach (var i in all) AddFolder(i.Folder);

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE NETSCAPE-Bookmark-file-1>");
        sb.AppendLine("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">");
        sb.AppendLine("<TITLE>Bookmarks</TITLE>");
        sb.AppendLine("<H1>Bookmarks</H1>");
        sb.AppendLine("<DL><p>");

        void Level(string? parent, int depth)
        {
            var pad = new string(' ', depth * 4);
            foreach (var f in folderList.Where(x => FavPath.Parent(x) == parent))
            {
                sb.Append(pad).Append("<DT><H3 ADD_DATE=\"").Append(now).Append("\">")
                  .Append(WebUtility.HtmlEncode(FavPath.NameOf(f))).AppendLine("</H3>");
                sb.Append(pad).AppendLine("<DL><p>");
                Level(f, depth + 1);
                sb.Append(pad).AppendLine("</DL><p>");
            }
            foreach (var (title, url, icon, _) in all.Where(x => FavPath.Normalize(x.Folder) == parent))
            {
                sb.Append(pad).Append("<DT><A HREF=\"").Append(WebUtility.HtmlEncode(url)).Append("\" ADD_DATE=\"").Append(now).Append('"');
                if (icon != null) sb.Append(" ICON=\"data:image/png;base64,").Append(Convert.ToBase64String(icon)).Append('"');
                sb.Append('>').Append(WebUtility.HtmlEncode(title)).AppendLine("</A>");
            }
        }
        Level(null, 1);

        sb.AppendLine("</DL><p>");
        JsonFile.WriteAtomic(path, sb.ToString());   // 一時ファイル経由（失敗しても、元のファイルを壊さない）
    }

    // フォルダー名（<H3>）、リンク（<A>）、階層の開始（<DL>）と終了（</DL>）を、出てきた順に拾う
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);   // 壊れた大きなファイルで固まらないように
    private static readonly Regex TokenRe = new(
        @"<H3[^>]*>(?<hn>.*?)</H3>|<A\s+(?<aa>[^>]*)>(?<at>.*?)</A>|(?<dl><DL\b[^>]*>)|(?<edl></DL\s*>)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout);
    // HREF は "..." のほか '...' や引用符なしも読む
    private static readonly Regex HrefRe = new(@"\bHREF\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>""']+))", RegexOptions.IgnoreCase, RegexTimeout);
    private static readonly Regex IconRe = new(@"\bICON\s*=\s*[""']?data:image/[a-z0-9.+-]+;base64,([^""'\s>]*)", RegexOptions.IgnoreCase, RegexTimeout);
    private static readonly Regex TagRe = new(@"<[^>]+>", RegexOptions.None, RegexTimeout);

    /// <summary>ブックマークHTMLを読む。お気に入り（フォルダー付き）と、空のフォルダーも含めたフォルダーの一覧を返す</summary>
    public static (List<(string Title, string Url, byte[]? Icon, string? Folder)> Items, List<string> Folders) Import(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        var list = new List<(string, string, byte[]?, string?)>();
        var folders = new List<string>();

        var stack = new List<string?>();   // <DL> の階層ごとのフォルダー名（いちばん外側は null）
        string? pending = null;            // 直前の <H3> のフォルダー名。次の <DL> がその中身になる

        string? Current() => FavPath.Normalize(string.Join(FavPath.Sep, stack.Where(s => s != null)!));

        try
        {
        foreach (Match m in TokenRe.Matches(text))
        {
            if (m.Groups["hn"].Success)
            {
                var name = FavPath.CleanName(WebUtility.HtmlDecode(TagRe.Replace(m.Groups["hn"].Value, "")));
                pending = name.Length == 0 ? "(名前なし)" : name;
            }
            else if (m.Groups["dl"].Success)
            {
                stack.Add(pending);
                pending = null;
                var cur = Current();
                if (cur != null && !folders.Contains(cur)) folders.Add(cur);
            }
            else if (m.Groups["edl"].Success)
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                var attrs = m.Groups["aa"].Value;
                var hm = HrefRe.Match(attrs);
                if (!hm.Success) continue;
                var url = WebUtility.HtmlDecode(hm.Groups[1].Success ? hm.Groups[1].Value : hm.Groups[2].Success ? hm.Groups[2].Value : hm.Groups[3].Value).Trim();
                if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                   || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                   || url.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase)
                   || url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))) continue;

                var title = WebUtility.HtmlDecode(TagRe.Replace(m.Groups["at"].Value, "")).Trim();
                if (title.Length == 0) title = url;

                byte[]? icon = null;
                var im = IconRe.Match(attrs);
                if (im.Success)
                {
                    try { icon = Convert.FromBase64String(im.Groups[1].Value); } catch (Exception ignoredEx1) { Program.LogIgnored("BookmarkIO.static", ignoredEx1); }
                }
                list.Add((title, url, icon, Current()));
            }
        }
        }
        catch (RegexMatchTimeoutException ex) { Program.LogIgnored("BookmarkIO.Import", ex); }   // 時間切れ: そこまでに読めた分を返す
        return (list, folders);
    }
}
