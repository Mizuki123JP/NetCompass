using System.Net;
using System.Net.Http;

namespace NetCompass;

/// <summary>
/// 環境設定のプロキシを、NetCompass 自身の通信（高速ダウンロード・翻訳・検索の候補・更新など）にも使う。
/// 書き方はブラウザー（--proxy-server）に合わせる： host:port ／ socks5://host:port ／ http=a:80;https=b:80;socks=c:1080。
/// 読み取れない指定は、直接つながずに失敗させる（IP アドレスが相手に見えないように）。このパソコン内あての通信は通さない
/// </summary>
internal sealed class AppProxy : IWebProxy
{
    private static readonly Uri Unusable = new("http://127.0.0.1:9");

    private readonly Uri? _all;
    private readonly Dictionary<string, Uri?> _byScheme = new(StringComparer.OrdinalIgnoreCase);

    public ICredentials? Credentials { get; set; }

    /// <summary>起動時に1回呼ぶ（ブラウザーと同じく、変更は再起動で反映）。空ならシステムの設定のまま</summary>
    public static void Install(string? setting)
    {
        var s = (setting ?? "").Trim();
        if (s.Length == 0 || !SettingsData.IsSafeProxy(s)) return;
        HttpClient.DefaultProxy = new AppProxy(s);
    }

    private AppProxy(string setting)
    {
        var entries = setting.Split(';', StringSplitOptions.RemoveEmptyEntries);
        foreach (var e in entries)
        {
            int eq = e.IndexOf('=');
            if (eq > 0) _byScheme[e[..eq]] = Parse(e[(eq + 1)..], e[..eq].Equals("socks", StringComparison.OrdinalIgnoreCase) ? "socks4" : "http");
        }
        if (_byScheme.Count == 0) _all = entries.Length > 0 ? Parse(entries[0], "http") : Unusable;
    }

    /// <summary>null は「直接つなぐ」（direct:// の指定）</summary>
    private static Uri? Parse(string value, string defaultScheme)
    {
        if (!value.Contains("://")) value = defaultScheme + "://" + value;
        if (value.StartsWith("direct://", StringComparison.OrdinalIgnoreCase)) return null;
        if (value.StartsWith("socks://", StringComparison.OrdinalIgnoreCase)) value = "socks5://" + value[8..];
        if (!Uri.TryCreate(value, UriKind.Absolute, out var u) || u.Host.Length == 0) return Unusable;
        return u.Port > 0 ? u : new UriBuilder(u) { Port = u.Scheme.StartsWith("socks") ? 1080 : 80 }.Uri;
    }

    public Uri? GetProxy(Uri destination)
    {
        if (_byScheme.Count == 0) return _all;
        var scheme = destination.Scheme switch { "ws" => "http", "wss" => "https", var x => x };
        if (_byScheme.TryGetValue(scheme, out var p)) return p;
        return _byScheme.TryGetValue("socks", out var socks) ? socks : null;
    }

    public bool IsBypassed(Uri host) => host.IsLoopback || GetProxy(host) == null;
}
