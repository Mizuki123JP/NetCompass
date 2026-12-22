using System.Text;
using System.Text.RegularExpressions;

namespace NetCompass;

public static class UrlHelper
{
    /// <summary>
    /// 表示用：%E3%83%A1... のような日本語等のエンコードを読める文字に戻す。
    /// %20 や %2F など ASCII のエンコードは意味が変わるのでそのまま残す。
    /// </summary>
    public static string ToDisplay(string url)
    {
        if (string.IsNullOrEmpty(url)) return url;
        // 文字の並びを入れ替える制御文字は、そのまま表示しない（%XX の形にする。アドレスの意味は変わらない）
        if (url.Any(IsBidiControl))
            url = string.Concat(url.Select(c => IsBidiControl(c) ? Uri.EscapeDataString(c.ToString()) : c.ToString()));
        if (!url.Contains('%')) return url;

        return Regex.Replace(url, "(?:%[0-9A-Fa-f]{2})+", m =>
        {
            string hex = m.Value;
            var bytes = new List<byte>();
            for (int i = 0; i < hex.Length; i += 3)
                bytes.Add(Convert.ToByte(hex.Substring(i + 1, 2), 16));

            var sb = new StringBuilder();
            int idx = 0;
            while (idx < bytes.Count)
            {
                byte b = bytes[idx];
                if (b < 0x80)                       // ASCII はエンコードのまま
                {
                    sb.Append(hex, idx * 3, 3);
                    idx++;
                    continue;
                }
                int len = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 0;
                if (len == 0 || idx + len > bytes.Count)
                {
                    sb.Append(hex, idx * 3, 3);
                    idx++;
                    continue;
                }
                try
                {
                    var ch = new UTF8Encoding(false, true).GetString(bytes.GetRange(idx, len).ToArray());
                    if (ch.Any(IsBidiControl)) sb.Append(hex, idx * 3, len * 3);   // 制御文字は戻さない
                    else sb.Append(ch);
                    idx += len;
                }
                catch
                {
                    sb.Append(hex, idx * 3, 3);
                    idx++;
                }
            }
            return sb.ToString();
        });
    }

    /// <summary>文字の並ぶ向きを変える制御文字（表示の偽装に使われる）</summary>
    public static bool IsBidiControl(char c)
        => c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>
    /// ページ内のリンクを、右クリックメニューから開いてよいか。アプリから開くと WebView2 の移動の制限が効かないことがあるので、
    /// 種類を限る。file: は PC 内のページから、netcompass: は NetCompass 自身のページ（ownPage）からだけ
    /// </summary>
    public static bool CanOpenLink(string? link, string? pageUrl, bool ownPage = false)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u)) return false;
        if (u.Scheme is "http" or "https" or "mailto" or "tel" or "blob") return true;
        if (u.IsFile) return ownPage || pageUrl?.StartsWith("file:", StringComparison.OrdinalIgnoreCase) == true;
        return ownPage && u.Scheme == "netcompass";
    }

    /// <summary>画像・動画・音声を、新しいタブで開いてよいか</summary>
    public static bool CanOpenMedia(string? src, string? pageUrl)
        => src != null && (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
            || src.StartsWith("data:video/", StringComparison.OrdinalIgnoreCase)
            || src.StartsWith("data:audio/", StringComparison.OrdinalIgnoreCase)
            || CanOpenLink(src, pageUrl));

    /// <summary>入力文字列をURLにする（URLならそのまま、単語なら検索）</summary>
    public static string Normalize(string input, string searchTemplate)
    {
        input = input.Trim();
        if (input.Length == 0) return "";

        if (Uri.TryCreate(input, UriKind.Absolute, out var u))
        {
            if (u.Scheme == "edge" || u.Scheme == "about") return input;
            if (PortalPage.IsPortal(input)) return PortalPage.Marker;
            if (MainWindow.InternalName(input) is { } page) return "netcompass://" + page;
            if (u.Scheme == "http" || u.Scheme == "https" || u.Scheme == "file") return u.AbsoluteUri;
        }
        // localhost・IPアドレス・「名前:ポート」は、自分のパソコンや社内の機器・開発中のサーバーを指すことが多く、
        // https の証明書も無いのがふつうなので、http:// で開く
        if (LocalUrl(input) is { } local) return local;

        if (!input.Contains(' ') && input.Contains('.') && LooksLikeHost(input) &&
            Uri.TryCreate("https://" + input, UriKind.Absolute, out var u2))
            return u2.AbsoluteUri;

        return searchTemplate.Replace("{q}", Uri.EscapeDataString(input));
    }

    // ───────── スキームの無い入力の判定 ─────────

    // ホスト名[:ポート][/パス...]。ホスト名は localhost・[IPv6]・IPv4・ドットを含まない名前（社内のサーバー名など）
    private static readonly Regex HostPort = new(
        @"^(?<host>localhost|\[[0-9A-Fa-f:.]+\]|\d{1,3}(?:\.\d{1,3}){3}|[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)(?::(?<port>\d{1,5}))?(?<rest>[/?#]\S*)?$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// スキームの無い「localhost」「192.168.0.1:8080」「[::1]:3000/path」「myserver:8080」を、http:// のURLにする。
    /// これらの形でなければ null（ポートが範囲外・IPアドレスの数字が255を超える、なども null）
    /// </summary>
    public static string? LocalUrl(string input)
    {
        var m = HostPort.Match(input.Trim());
        if (!m.Success) return null;
        var host = m.Groups["host"].Value;
        var port = m.Groups["port"];
        if (port.Success && (!int.TryParse(port.Value, out var pn) || pn < 1 || pn > 65535)) return null;

        bool ip4 = host.Length > 0 && char.IsDigit(host[0]) && host.Count(c => c == '.') == 3;
        if (ip4 && host.Split('.').Any(p => !int.TryParse(p, out var n4) || n4 > 255)) return null;   // 「\d」は全角・アラビア数字なども通すので、int.Parse だと例外になる
        bool v6 = host.StartsWith('[');
        bool localhost = host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        // 名前だけ（ドット無し）は、ポートが付いているときだけ（「intranet」だけでは、検索語と区別できない）
        bool nameWithPort = port.Success && host.Any(char.IsLetter) && !ip4 && !v6;
        if (!(localhost || ip4 || v6 || nameWithPort)) return null;

        return Uri.TryCreate("http://" + input.Trim(), UriKind.Absolute, out var u) ? u.AbsoluteUri : null;
    }

    // ドメインの最後の部分としてありえない拡張子（readme.txt や 3.14 を、サイトの名前と間違えないため）
    private static readonly HashSet<string> NotTld = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "pdf", "png", "jpg", "jpeg", "gif", "bmp", "doc", "docx", "xls", "xlsx", "ppt", "pptx",
        "csv", "json", "xml", "htm", "html", "exe", "log", "ini",
    };

    /// <summary>「ドットを含む、スペースの無い入力」が、サイトの名前に見えるか（最後の部分が数字だけ・ファイルの拡張子・空なら false）</summary>
    public static bool LooksLikeHost(string input)
    {
        var host = input.Trim();
        int cut = host.IndexOfAny(new[] { '/', '?', '#' });
        if (cut >= 0) host = host[..cut];
        int colon = host.LastIndexOf(':');
        if (colon >= 0 && !host.EndsWith(']')) host = host[..colon];   // :ポート を除く
        int dot = host.LastIndexOf('.');
        var last = dot >= 0 ? host[(dot + 1)..] : host;
        if (last.Length == 0 || last.All(char.IsDigit)) return false;
        return !NotTld.Contains(last);
    }
}
