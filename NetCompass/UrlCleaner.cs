using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>
/// URLから追跡用の情報（utm_* や fbclid など、「どこから来たか」を知らせるためだけのもの）を取り除く。
/// ページの中身を決める情報（検索語・動画のID・ページ番号など）は消さない。迷うものは残す方針。
/// 取り除くのは、クエリ（?以降）のパラメータと、検索サイトなどのリダイレクト用のURLの包みだけ。
/// 残したパラメータの書き方（エンコード・順番）や、#以降はそのまま。
/// </summary>
public static class UrlCleaner
{
    // どのサイトでも追跡用とみなす名前（小文字で比較）
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "fbclid", "gclid", "gclsrc", "dclid", "gbraid", "wbraid", "msclkid", "yclid", "twclid", "ttclid", "li_fat_id",
        "igshid", "igsh", "mc_cid", "mc_eid", "_hsenc", "_hsmi", "hsctatracking", "mkt_tok", "vero_id", "vero_conv",
        "oly_enc_id", "oly_anon_id", "_ga", "_gl", "s_cid", "spm", "scid", "ref_src", "ref_url",
    };
    // この前置きで始まる名前も追跡用（utm_source・pk_campaign など）
    private static readonly string[] CommonPrefixes = { "utm_", "pk_", "mtm_", "piwik_", "hsa_", "fb_", "ga_" };

    // 特定のサイトでだけ追跡用とみなす名前（他のサイトでは意味が違うことがあるため、サイトを限る）
    private static readonly string[] GoogleSearch = { "ved", "ei", "usg", "sxsrf", "sca_esv", "gs_lcp", "gs_lp", "sclient", "uact", "oq", "sa", "rlz", "biw", "bih", "dpr" };
    private static readonly string[] ShareIds = { "si", "feature", "pp" };           // YouTube・Spotify の共有リンクの識別子
    private static readonly string[] TwitterShare = { "s", "t" };                    // X（Twitter）の共有リンクの識別子
    private static readonly string[] RedditShare = { "share_id", "ref", "ref_source" };

    // Amazon・Google のホストは、「amazon.（何でも）」「google.（何でも）」ではなく、実在するドメインの形だけに限る。
    // 緩いと amazon.example.org や google.evil.com のような別のサイトまで、同じサイトとして扱ってしまう（host は小文字にしてから渡す）
    private static readonly Regex AmazonHostRe = new(
        @"(^|\.)amazon\.(com|co\.jp|co\.uk|de|fr|it|es|ca|com\.au|com\.br|com\.mx|in|nl|se|pl|sg|ae|sa|com\.tr|com\.be|eg|cn)$",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex GoogleHostRe = new(
        @"^(www\.)?google\.(com|co\.[a-z]{2}|com\.[a-z]{2}|[a-z]{2})$",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static bool IsAmazonHost(string host) => AmazonHostRe.IsMatch(host);
    private static bool IsGoogleHost(string host) => GoogleHostRe.IsMatch(host);

    /// <summary>取り除いた結果。Removed は、取り除いた情報の数（リダイレクトの包みを外したときも1つと数える）</summary>
    public static (string Url, int Removed) Clean(string url) => Clean(url, 0);

    private static (string Url, int Removed) Clean(string url, int depth)
    {
        url = (url ?? "").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            return (url, 0);

        // 検索サイトなどが挟むリダイレクト用のURLは、行き先のURLを取り出す（1段だけ）
        if (depth == 0 && Unwrap(u) is { } target)
        {
            var inner = Clean(target, 1);
            return (inner.Url, inner.Removed + 1);
        }

        string host = u.Host.ToLowerInvariant();
        int removed = 0;

        // #以降は、そのまま残す
        string fragment = "";
        int hash = url.IndexOf('#');
        if (hash >= 0) { fragment = url.Substring(hash); url = url.Substring(0, hash); }

        string query = "";
        int q = url.IndexOf('?');
        if (q >= 0) { query = url.Substring(q + 1); url = url.Substring(0, q); }

        // Amazon の「/ref=…」（どこから来たかを表す、パスの末尾）
        if (IsAmazonHost(host))
        {
            var cleaned = Regex.Replace(url, @"/ref=[^/?#]*", "", RegexOptions.IgnoreCase);
            if (cleaned != url) { url = cleaned; removed++; }
        }

        if (query.Length > 0)
        {
            string path = u.AbsolutePath.ToLowerInvariant();
            var kept = new List<string>();
            foreach (var part in query.Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                var name = Decode(eq >= 0 ? part.Substring(0, eq) : part).ToLowerInvariant();
                if (IsTracking(name, host, path)) removed++;
                else kept.Add(part);
            }
            query = kept.Count > 0 ? "?" + string.Join("&", kept) : "";
        }
        return (url + query + fragment, removed);
    }

    private static bool IsTracking(string name, string host, string path)
    {
        if (Common.Contains(name)) return true;
        foreach (var p in CommonPrefixes) if (name.StartsWith(p, StringComparison.Ordinal)) return true;

        if (IsGoogleHost(host) && path == "/search") return GoogleSearch.Contains(name);
        if (HostIs(host, "youtube.com") || host == "youtu.be" || HostIs(host, "spotify.com")) return ShareIds.Contains(name);
        if (HostIs(host, "x.com") || HostIs(host, "twitter.com")) return TwitterShare.Contains(name);
        if (HostIs(host, "reddit.com")) return RedditShare.Contains(name);
        if (IsAmazonHost(host))
            return name == "ref" || name.StartsWith("ref_", StringComparison.Ordinal) || name.StartsWith("pf_rd_", StringComparison.Ordinal)
                   || name.StartsWith("pd_rd_", StringComparison.Ordinal) || name == "qid" || name == "sr" || name == "content-id";
        return false;
    }

    /// <summary>Google の検索結果のリンク（/url?q=…）や Facebook の外部リンク（l.php?u=…）の、行き先のURL（無ければ null）</summary>
    private static string? Unwrap(Uri u)
    {
        string host = u.Host.ToLowerInvariant();
        string? value = null;
        if (IsGoogleHost(host) && u.AbsolutePath == "/url")
            value = QueryValue(u.Query, "q") ?? QueryValue(u.Query, "url");
        else if ((host == "l.facebook.com" || host == "lm.facebook.com") && u.AbsolutePath == "/l.php")
            value = QueryValue(u.Query, "u");
        if (value == null) return null;
        return Uri.TryCreate(value, UriKind.Absolute, out var t) && (t.Scheme == Uri.UriSchemeHttp || t.Scheme == Uri.UriSchemeHttps) ? value : null;
    }

    private static string? QueryValue(string query, string key)
    {
        foreach (var part in query.TrimStart('?').Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(Decode(part.Substring(0, eq)), key, StringComparison.OrdinalIgnoreCase)) return Decode(part.Substring(eq + 1));
        }
        return null;
    }

    private static string Decode(string s)
    {
        try { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
        catch (Exception) { return s; }
    }

    private static bool HostIs(string host, string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
}
