using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// フォーム送信（GET 以外）で開いたアドレスを、しばらく覚えておく。
/// その結果のダウンロードを高速ダウンロードが GET で取り直すと、別の内容になり得るので、標準のダウンロードに任せるため
/// </summary>
internal static class PostRequestLog
{
    private static readonly ConcurrentDictionary<string, DateTime> Recent = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<CoreWebView2, object> Attached = new();
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(30);

    public static void Attach(CoreWebView2 core)
    {
        if (Attached.TryGetValue(core, out _)) return;
        Attached.Add(core, new object());
        // ページの移動（Document）だけを見る
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested += (sender, e) =>
        {
            try
            {
                if (e.ResourceContext != CoreWebView2WebResourceContext.Document) return;
                var key = Key(e.Request.Uri);
                if (string.Equals(e.Request.Method, "GET", StringComparison.OrdinalIgnoreCase)) { Recent.TryRemove(key, out _); return; }
                foreach (var old in Recent.Where(p => DateTime.UtcNow - p.Value > Keep).ToList()) Recent.TryRemove(old.Key, out _);
                Recent[key] = DateTime.UtcNow;
            }
            catch (Exception ex) { Program.LogIgnored("PostRequestLog", ex); }
        };
    }

    public static bool WasPosted(string url) => Recent.TryGetValue(Key(url), out var at) && DateTime.UtcNow - at <= Keep;

    private static string Key(string url)
    {
        int hash = url.IndexOf('#');
        return hash < 0 ? url : url[..hash];
    }
}
