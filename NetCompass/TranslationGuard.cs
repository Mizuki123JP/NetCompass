using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>
/// 翻訳を使ってはいけない環境の判定（プライバシー優先）。Stealth ウィンドウ、ログイン・認証・会員登録・決済などのページ。
/// ここは「URL と ウィンドウの種類」で決まるもの。ページの中身（パスワード欄など）の判定は MainWindow.Translate.cs の検査で行う。
/// </summary>
public static class TranslationGuard
{
    public const string StealthReason = "Stealth ウィンドウでは翻訳を使えません";
    public const string SensitiveReason = "ログイン・会員登録・決済などのページでは、翻訳を使えません";
    public const string UnsupportedReason = "このページは翻訳できません";
    public const string FormReason = "ログインや個人情報・決済情報の入力欄があるため、このページでは翻訳を使えません";

    // パスや先頭のホスト名に、これらの語（記号で区切られた1語）があれば、個人情報の入力が主目的のページとみなす
    private static readonly HashSet<string> SensitiveWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "login", "logon", "signin", "signup", "register", "registration", "password", "passwd", "passcode",
        "checkout", "payment", "payments", "billing", "auth", "authenticate", "authorize", "sso", "oauth", "saml",
        "verify", "verification", "mfa", "2fa", "otp", "unlock", "createaccount", "newaccount",
    };
    private static readonly HashSet<string> SensitiveHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "login", "signin", "accounts", "account", "auth", "sso", "id", "pay", "payment", "checkout", "secure",
    };
    private static readonly Regex Splitter = new(@"[/_\-.]+", RegexOptions.Compiled);

    /// <summary>翻訳してはいけない理由（翻訳してよいなら null）。通信の直前にも必ず呼ぶ</summary>
    public static string? BlockReason(bool stealth, string? url)
    {
        if (stealth) return StealthReason;
        return UrlBlockReason(url);
    }

    public static string? UrlBlockReason(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return UnsupportedReason;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return UnsupportedReason;   // about: / netcompass: / file: など
        if (AuthFlow.IsAuthUrl(url)) return SensitiveReason;

        var host = u.Host.ToLowerInvariant();
        int dot = host.IndexOf('.');
        if (dot > 0 && SensitiveHosts.Contains(host.Substring(0, dot))) return SensitiveReason;
        foreach (var w in Splitter.Split(u.AbsolutePath))
            if (w.Length > 0 && SensitiveWords.Contains(w)) return SensitiveReason;
        return null;
    }

    /// <summary>メニューに「翻訳」を出すかどうか（Stealth・翻訳できないページでは、項目そのものを出さない）</summary>
    public static bool ShouldOfferMenu(bool stealth, string? url)
        => !stealth && !string.Equals(UrlBlockReason(url), UnsupportedReason, StringComparison.Ordinal);
}
