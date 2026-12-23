using System.Net;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>読み込み失敗時に表示する、NetCompass オリジナルのエラー画面</summary>
public static class ErrorPage
{
    /// <summary>自分で中止したとき（Esc など）はエラー画面を出さない</summary>
    public static bool ShouldReplace(CoreWebView2WebErrorStatus status)
        => status != CoreWebView2WebErrorStatus.OperationCanceled;

    // ───────── 証明書エラーを承知のうえで開くサイト（NetCompass を終了するまで有効） ─────────
    // 許可は「通常／Stealth」「ホスト」「ポート」ごとに分ける。値は、許可後に最初に見た証明書の指紋
    // （まだ見ていなければ null）。あとで別の証明書に変わったときは、許可しない
    private static readonly Dictionary<string, string?> _certAllowed = new(StringComparer.OrdinalIgnoreCase);

    private static string CertKey(string host, int port, bool stealth)
    {
        // 日本語ドメインは、表記（日本語／Punycode）が違っても同じサイトとして扱う
        try { host = new System.Globalization.IdnMapping().GetAscii(host); } catch (ArgumentException) { }
        return (stealth ? "s|" : "n|") + host + ":" + port;
    }

    /// <summary>このアドレスは、証明書エラーを承知で開く許可を出したホストとポートか（鍵の表示に使う）</summary>
    public static bool IsCertBypassed(string? url, bool stealth)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return false;
        var key = CertKey(u.Host, u.Port, stealth);
        lock (_certAllowed) return _certAllowed.ContainsKey(key);
    }

    /// <summary>「危険を承知で開く」を出してよい状態か。取り消された（失効した）証明書は、進ませない</summary>
    public static bool CanProceed(CoreWebView2WebErrorStatus status)
        => IsCertificateError(status) && status != CoreWebView2WebErrorStatus.CertificateRevoked;

    /// <summary>証明書エラーの通知への返事（タブ・ポップアップ・アプリの窓で共通）</summary>
    public static void HandleCertError(CoreWebView2ServerCertificateErrorDetectedEventArgs e, bool stealth)
    {
        string host = ""; int port = 443;
        try { var ru = new Uri(e.RequestUri); host = ru.Host; port = ru.Port; } catch (Exception ex) { Program.LogIgnored("ErrorPage.HandleCertError", ex); }
        e.Action = e.ErrorStatus != CoreWebView2WebErrorStatus.CertificateRevoked
                   && IsCertAllowed(host, port, stealth, Fingerprint(e.ServerCertificate))
            ? CoreWebView2ServerCertificateErrorAction.AlwaysAllow
            : CoreWebView2ServerCertificateErrorAction.Cancel;
    }

    public const string ProceedPrefix = "netcompass://proceed";

    public static bool IsCertificateError(CoreWebView2WebErrorStatus status) => status is
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect
        or CoreWebView2WebErrorStatus.CertificateExpired
        or CoreWebView2WebErrorStatus.CertificateRevoked
        or CoreWebView2WebErrorStatus.CertificateIsInvalid;

    /// <summary>このホスト・ポートの証明書エラーを通してよいか。fingerprint は、いま届いた証明書の指紋</summary>
    public static bool IsCertAllowed(string? host, int port, bool stealth, string? fingerprint)
    {
        if (string.IsNullOrEmpty(host)) return false;
        var key = CertKey(host, port, stealth);
        lock (_certAllowed)
        {
            if (!_certAllowed.TryGetValue(key, out var known)) return false;
            if (string.IsNullOrEmpty(fingerprint)) return known == null;   // 指紋を取れないときは、まだ何も見ていない場合だけ通す
            if (known == null) { _certAllowed[key] = fingerprint; return true; }   // 許可後に最初に見た証明書を覚える
            return string.Equals(known, fingerprint, StringComparison.Ordinal);    // 別の証明書に変わっていたら通さない
        }
    }

    public static void AllowCert(string host, int port, bool stealth)
    {
        if (string.IsNullOrEmpty(host)) return;
        lock (_certAllowed) _certAllowed[CertKey(host, port, stealth)] = null;   // 許し直したときは、指紋も取り直す
    }

    /// <summary>証明書の指紋（PEM 全体の SHA-256）。取れなければ null</summary>
    public static string? Fingerprint(CoreWebView2Certificate? cert)
    {
        try
        {
            var pem = cert?.ToPemEncoding();
            if (string.IsNullOrEmpty(pem)) return null;
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pem)));
        }
        catch (Exception) { return null; }
    }

    /// <summary>「危険を承知で開く」リンク（netcompass://proceed?url=...）から、開く先の URL を取り出す。https だけ受け付ける</summary>
    public static string? ParseProceedUrl(string? uri)
    {
        if (string.IsNullOrEmpty(uri) || !uri.StartsWith(ProceedPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        int q = uri.IndexOf("url=", StringComparison.OrdinalIgnoreCase);
        if (q < 0) return null;
        string raw = uri.Substring(q + 4);
        int amp = raw.IndexOf('&');
        if (amp >= 0) raw = raw.Substring(0, amp);
        string target;
        try { target = Uri.UnescapeDataString(raw); } catch { return null; }
        if (!Uri.TryCreate(target, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(u.Host)) return null;
        return target;
    }

    /// <summary>同じ原因でも毎回同じ文にならないように、候補から1つ選ぶ</summary>
    private static string Pick(params string[] choices) => choices[Random.Shared.Next(choices.Length)];

    private static (string Title, string Detail, string[] Tips) Describe(CoreWebView2WebErrorStatus status, string host)
    {
        switch (status)
        {
            case CoreWebView2WebErrorStatus.HostNameNotResolved:
                return ("サイトが見つかりません",
                        Pick($"「{host}」のアドレスを調べましたが、見つかりませんでした。", $"コンパスをぐるりと回してみましたが、「{host}」の場所がわかりませんでした。", $"「{host}」という行き先は、地図に載っていないようです。", $"「{host}」を探しに出ましたが、たどり着けませんでした。つづりを確かめてみませんか。", $"「{host}」の住所が引けませんでした。一文字違いが隠れているかもしれません。"),
                        new[] { "アドレスにタイプミスがないか確認してください", "インターネットに接続されているか確認してください", "しばらくしてからもう一度お試しください" });
            case CoreWebView2WebErrorStatus.CannotConnect:
            case CoreWebView2WebErrorStatus.ServerUnreachable:
                return ("サーバーに接続できません",
                        Pick($"「{host}」に接続できませんでした。サイトが停止しているか、ネットワークに問題がある可能性があります。", $"「{host}」の扉をノックしましたが、開きませんでした。", $"「{host}」までの航路が、いまは通れないようです。", $"「{host}」はお留守かもしれません。少し時間をおいて訪ねてみてください。"),
                        new[] { "インターネットに接続されているか確認してください", "ファイアウォールやプロキシの設定を確認してください", "しばらくしてからもう一度お試しください" });
            case CoreWebView2WebErrorStatus.Timeout:
                return ("応答がありません",
                        Pick($"「{host}」からの応答が時間内にありませんでした。", $"「{host}」の返事をしばらく待ちましたが、届きませんでした。", $"「{host}」はとても忙しいようです。時間をおいて声をかけてみてください。", $"「{host}」への便りが、まだ戻ってきません。"),
                        new[] { "回線が混み合っている可能性があります", "しばらくしてからもう一度お試しください" });
            case CoreWebView2WebErrorStatus.ConnectionAborted:
            case CoreWebView2WebErrorStatus.ConnectionReset:
            case CoreWebView2WebErrorStatus.Disconnected:
                return ("接続が切断されました",
                        Pick($"「{host}」との接続が途中で切れました。", $"「{host}」との通信の糸が、途中でぷつりと切れました。", $"「{host}」と話している途中で、回線が途切れてしまいました。", $"「{host}」から接続が打ち切られました。もう一度呼びかけてみてください。"),
                        new[] { "インターネットの接続状態を確認してください", "もう一度読み込んでみてください" });
            case CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect:
            case CoreWebView2WebErrorStatus.CertificateExpired:
            case CoreWebView2WebErrorStatus.CertificateRevoked:
            case CoreWebView2WebErrorStatus.CertificateIsInvalid:
            case CoreWebView2WebErrorStatus.ClientCertificateContainsErrors:
                return ("安全な接続を確認できません",
                        Pick($"「{host}」のセキュリティ証明書に問題があるため、ページを開くのを中止しました。", $"「{host}」の身分証明書が確認できないため、ここで引き返しました。", $"「{host}」が本物かどうか確かめられなかったので、念のため止めています。"),
                        new[] { "パソコンの日付と時刻が正しいか確認してください", "アドレスが正しいか確認してください", "公共の無線LANでは、接続の手続きが必要な場合があります" });
            default:
                return ("ページを表示できません",
                        Pick($"「{host}」を読み込めませんでした。", $"「{host}」のページは、うまく開けませんでした。", $"「{host}」への道の途中で、何かにつまずいたようです。", $"「{host}」を開こうとしましたが、今回は失敗しました。"),
                        new[] { "アドレスが正しいか確認してください", "インターネットに接続されているか確認してください", "しばらくしてからもう一度お試しください" });
        }
    }

    /// <summary>何がダメだったのかを、具体的に説明する。code は net::ERR_…（取れなければ分類から説明）</summary>
    private static string Reason(string? code, CoreWebView2WebErrorStatus status, Uri? u)
    {
        string host = u?.Host ?? "";
        int port = u?.Port ?? -1;
        string at = port > 0 ? $"ポート {port}" : "指定のポート";
        var c = (code ?? "").Replace("net::", "");
        if (c.StartsWith("ERR_CERT_"))
            return c switch
            {
                "ERR_CERT_DATE_INVALID" => "証明書の有効期限が切れているか、まだ有効になっていません（パソコンの日時のずれでも起こります）。",
                "ERR_CERT_COMMON_NAME_INVALID" => $"証明書に書かれた名前が「{host}」と一致しません。",
                "ERR_CERT_AUTHORITY_INVALID" => "証明書を発行した機関が信頼されていません（自己署名の証明書など）。",
                "ERR_CERT_REVOKED" => "証明書が発行元によって取り消されています。",
                _ => "サイトの証明書が正しくありません。",
            };
        return c switch
        {
            "ERR_NAME_NOT_RESOLVED" => $"DNSで「{host}」に対応するIPアドレスが見つかりませんでした。",
            "ERR_NAME_RESOLUTION_FAILED" => "DNSサーバーへの問い合わせ自体に失敗しました。",
            "ERR_CONNECTION_REFUSED" => $"{at} への接続を相手に拒否されました。そのポートで待ち受けているサーバーがないか、ファイアウォールで止められています。",
            "ERR_CONNECTION_TIMED_OUT" or "ERR_TIMED_OUT" => $"{at} に接続を試みましたが、時間内に返事がありませんでした。",
            "ERR_CONNECTION_RESET" => "通信の途中で、相手側か途中の機器が接続を強制的に切りました（接続のリセット）。",
            "ERR_CONNECTION_CLOSED" => "相手が何も返さないまま接続を閉じました。",
            "ERR_CONNECTION_ABORTED" => "接続が中断されました。",
            "ERR_CONNECTION_FAILED" => $"{at} に接続できませんでした。",
            "ERR_EMPTY_RESPONSE" => "サーバーにはつながりましたが、データが何も返ってきませんでした。",
            "ERR_ADDRESS_UNREACHABLE" => "このIPアドレスへ届く経路がありません。",
            "ERR_ADDRESS_INVALID" => "IPアドレスの指定が正しくありません。",
            "ERR_UNSAFE_PORT" => $"ポート {port} は、安全のためにブラウザーで使えない番号です。",
            "ERR_INTERNET_DISCONNECTED" => "パソコンがインターネットにつながっていません。",
            "ERR_NETWORK_CHANGED" => "読み込み中にネットワークが切り替わりました。",
            "ERR_NETWORK_ACCESS_DENIED" => "ネットワークへのアクセスが、セキュリティソフトなどに止められています。",
            "ERR_PROXY_CONNECTION_FAILED" => "プロキシサーバーに接続できませんでした。プロキシの設定を確認してください。",
            "ERR_TUNNEL_CONNECTION_FAILED" => "プロキシ経由の接続を作れませんでした。",
            "ERR_SSL_PROTOCOL_ERROR" => "暗号化通信（SSL/TLS）の手順で失敗しました。",
            "ERR_SSL_VERSION_OR_CIPHER_MISMATCH" => "サーバーと使える暗号化の方式が合いません（古い方式しか対応していない可能性があります）。",
            "ERR_TOO_MANY_REDIRECTS" => "転送が何度も繰り返されて、終わりませんでした。",
            "ERR_INVALID_RESPONSE" or "ERR_INVALID_HTTP_RESPONSE" => "サーバーの返事が正しい形式ではありませんでした。",
            "ERR_BLOCKED_BY_CLIENT" => "ブラウザー側の機能（広告ブロックなど）に止められました。",
            "ERR_FILE_NOT_FOUND" => "指定されたファイルがありません。",
            "ERR_ACCESS_DENIED" => "アクセスする権限がありません。",
            _ => status switch
            {
                CoreWebView2WebErrorStatus.HostNameNotResolved => "ホスト名からIPアドレスを調べられませんでした。",
                CoreWebView2WebErrorStatus.CannotConnect => $"{at} に接続できませんでした。",
                CoreWebView2WebErrorStatus.ServerUnreachable => "サーバーまで通信が届きませんでした。",
                CoreWebView2WebErrorStatus.Timeout => "時間内に返事がありませんでした。",
                CoreWebView2WebErrorStatus.ConnectionReset => "接続がリセットされました。",
                _ => "詳しい原因は特定できませんでした。下のエラー名を参考にしてください。",
            },
        };
    }

    private static string? _iconUri;

    /// <summary>app.ico を data URI にして返す（エラー画面のアイコン用）</summary>
    public static string IconUri()
    {
        if (_iconUri != null) return _iconUri;
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
            using var ms = new System.IO.MemoryStream();
            info.Stream.CopyTo(ms);
            _iconUri = "data:image/x-icon;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("ErrorPage.IconUri", ignoredEx1); _iconUri = ""; }
        return _iconUri;
    }

    public static string Build(string url, CoreWebView2WebErrorStatus status, string homeUrl, string? netError = null, string? testKey = null) => ThemeManager.MetroPageCss(BuildRaw(url, status, homeUrl, netError, testKey));

    private static string BuildRaw(string url, CoreWebView2WebErrorStatus status, string homeUrl, string? netError = null, string? testKey = null)
    {
        string host = url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host)) host = u.Host;

        var (title, detail, tips) = Describe(status, host);
        string E(string s) => WebUtility.HtmlEncode(s);
        var tipHtml = string.Concat(tips.Select(t => $"<li>{E(t)}</li>"));

        // 証明書の問題のときは、危険を承知で開く道も用意する（目立たない小さなリンク）
        string proceedHtml = "";
        if (CanProceed(status) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            string proceedHref = E(ProceedPrefix + "?url=" + Uri.EscapeDataString(url));
            string proceedHost = E(host);
            proceedHtml = $@"<div class=""warn""><p>このまま開くと、やり取りする情報（パスワードなど）が第三者に見られたり、書き換えられたりするおそれがあります。信頼できるサイトのときだけ進んでください。</p>
  <a class=""danger"" href=""{proceedHref}"">危険を承知で「{proceedHost}」にアクセスする（非推奨）</a></div>";
        }

        else if (status == CoreWebView2WebErrorStatus.CertificateRevoked)
            proceedHtml = @"<div class=""warn""><p>この証明書は発行元によって取り消されているため、このサイトは開けません。</p></div>";

        return $@"<!DOCTYPE html>
<html lang=""ja""><head><meta charset=""utf-8"">
<title>{E(title)}</title>
<style>
  html{{min-height:100%;background:linear-gradient(#F6F8FC,#E4EAF4) fixed;}}
  body{{margin:0;}}
  body{{font-family:Meiryo,'Yu Gothic UI',sans-serif;color:#1F2D45;}}
  .wrap{{max-width:640px;margin:0 auto;padding:64px 32px;}}
  .icon{{width:96px;height:96px;}}
  h1{{font-size:26px;margin:18px 0 8px;color:#2B5496;}}
  .detail{{font-size:14px;line-height:1.8;margin:0 0 20px;word-break:break-all;}}
  .box{{position:relative;background:#fff;border:1px solid #7F8FA9;padding:12px 20px;}}
  .box .hato{{position:absolute;right:14px;bottom:100%;}}
  {Mascot.Css}
  {MascotGame.Css}
  .box b{{font-size:13px;}}
  ul{{margin:8px 0 4px;padding-left:20px;font-size:13px;line-height:1.9;}}
  .btns{{margin-top:22px;}}
  a.btn{{display:inline-block;margin-right:8px;padding:6px 18px;border:1px solid #7F8FA9;
        background:linear-gradient(#FFFFFF,#DCE4F0);color:#1F2D45;text-decoration:none;font-size:13px;}}
  a.btn:hover{{border-color:#3B6AB0;background:#EAF2FD;}}
  a.main{{border-color:#2A5090;}}
  .warn{{margin-top:26px;font-size:12px;line-height:1.7;color:#6B4A4A;}}
  .warn p{{margin:0 0 6px;}}
  a.danger{{color:#B03030;font-size:12px;}}
  .code{{margin-top:26px;font-size:11px;color:#6B7A94;word-break:break-all;}}
</style></head><body><div class=""wrap"">
<img class=""icon"" src=""{IconUri()}"" alt="""">
<h1>{E(title)}</h1>
<p class=""detail"">{E(detail)}</p>
<p class=""detail""><b>理由:</b> {E(Reason(netError, status, u))}</p>
{MascotGame.Panel}
<div class=""box"">{Mascot.Html}<b>お試しください:</b><ul>{tipHtml}</ul></div>
{MascotGame.Html}
<div class=""btns"">
  <a class=""btn main"" href=""{E(url)}"">もう一度試す</a>
  <a class=""btn"" href=""{E(homeUrl)}"">ホームページへ</a>
  {(testKey != null && u?.Scheme is "http" or "https" ? $@"<a class=""btn"" href=""{E("netcompass://net?k=" + testKey + "&q=" + Uri.EscapeDataString(url))}"">このアドレスを接続テスト</a>" : "")}
</div>
{proceedHtml}
<div class=""code"">{E(url)}<br>エラー: {E(string.IsNullOrEmpty(netError) ? status.ToString() : netError)}</div>
</div><script>{MascotGame.Js}</script></body></html>";
    }
}
