namespace NetCompass;

/// <summary>
/// ログイン（Google / Apple / Microsoft など）や、決済の本人認証（3Dセキュア）のページかどうかを判定する。
/// これらは「ポップアップ」で開かれることが多いので、ポップアップブロックの対象外にしたり、
/// 組み込みブラウザーを嫌うサービスのために標準のユーザーエージェントで開いたりするのに使う。
/// </summary>
public static class AuthFlow
{
    private static readonly string[] HostSuffixes =
    {
        "accounts.google.com", "accounts.youtube.com",
        "appleid.apple.com", "idmsa.apple.com", "account.apple.com",
        "login.microsoftonline.com", "login.live.com", "login.microsoft.com",
        "github.com", "gitlab.com",
        "facebook.com", "api.twitter.com", "x.com",
        "access.line.me", "auth0.com", "okta.com", "oktapreview.com",
        "paypal.com", "hooks.stripe.com", "js.stripe.com", "checkout.stripe.com",
        "secure.adyen.com", "checkoutshopper-live.adyen.com", "checkoutshopper-test.adyen.com",
        "cardinalcommerce.com", "songbirdstag.cardinalcommerce.com",
        "secure5.arcot.com", "verifiedbyvisa.com", "securecode.com", "id.jcb.co.jp",
    };

    // これらは広いサービスなので、ログイン／認可のパスのときだけ対象にする
    private static readonly HashSet<string> Broad = new()
    {
        "github.com", "gitlab.com", "facebook.com", "x.com", "paypal.com",
    };

    // 3Dセキュア（カード会社の本人確認）やログインでよく使われる語
    private static readonly string[] Keywords =
    {
        "3dsecure", "3d-secure", "3ds", "threeds", "acs.", "/acs", "authenticate", "/oauth", "/authorize",
        "/signin", "/login", "/sso", "/saml",
    };

    /// <summary>
    /// 名前の分かっているログイン・本人認証のサービスか。ポップアップブロックを通すのはこれだけ。
    /// （IsAuthUrl の「ホスト名に auth を含む」などの推測は、誰でも名乗れるので、ブロックの例外には使わない）
    /// </summary>
    public static bool IsKnownAuthUrl(string? url) => Match(url, guess: false);

    /// <summary>ログインらしいページか（推測を含む。ユーザーエージェントの切り替えに使う）</summary>
    public static bool IsAuthUrl(string? url) => Match(url, guess: true);

    private static bool Match(string? url, bool guess)
    {
        if (string.IsNullOrEmpty(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return false;

        string host = u.Host.ToLowerInvariant();
        foreach (var s in HostSuffixes)
        {
            if (host == s || host.EndsWith("." + s))
                return !Broad.Contains(s) || HasAuthKeyword(u);
        }
        return guess && HasAuthKeyword(u) && (host.StartsWith("acs") || host.Contains("3ds") || host.Contains("secure")
                                     || host.Contains("auth") || host.Contains("login") || host.Contains("sso")
                                     || host.Contains("accounts"));
    }

    private static bool HasAuthKeyword(Uri u)
    {
        string t = (u.Host + u.AbsolutePath).ToLowerInvariant();
        foreach (var k in Keywords) if (t.Contains(k)) return true;
        return false;
    }
}
