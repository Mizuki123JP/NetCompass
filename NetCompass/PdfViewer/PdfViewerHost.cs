using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>Web の PDF を、Edge のビューワーの代わりに NetCompass のビューワー（pdf.js）で表示する。アドレスは元のまま</summary>
internal static class PdfViewerHost
{
    private const string Host = "https://ncpdf.invalid/";
    // これより大きい PDF は、全体をメモリに読まずに、Edge の標準のビューワーに任せる
    private const long MaxViewerBytes = 100L * 1024 * 1024;

    private sealed class State
    {
        public readonly Dictionary<string, byte[]> Data = new();
        public readonly Queue<string> Order = new();
        public readonly Queue<string> Tokens = new();   // 表示したビューワーの合言葉。これを知らない要求には応答しない
        public string? Url;
        public readonly HashSet<string> Allowed = new();
        public Action? Print;
        public Func<double>? Zoom;
        public Action? Find;
        public string? ScrollBarId;
    }

    private static readonly ConditionalWeakTable<CoreWebView2, State> States = new();
    private static readonly Lazy<byte[]> PdfJsArchive = new(() => Resource("pdfjs.zip"), LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly ConcurrentDictionary<string, Lazy<byte[]?>> PdfJsFiles = new(StringComparer.Ordinal);
    private static readonly List<WeakReference<CoreWebView2>> Cores = new();
    private const string ScrollBarMark = "/* スクロールバー";

    static PdfViewerHost() => ThemeManager.Changed += RepaintScrollBars;

    private static string WithoutFragment(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        int hash = value.IndexOf('#');
        return hash < 0 ? value : value[..hash];
    }

    public static bool IsViewing(CoreWebView2 core) =>
        States.TryGetValue(core, out var s) && s.Url != null
        && string.Equals(WithoutFragment(s.Url), WithoutFragment(core.Source), StringComparison.Ordinal);

    /// <summary>画面に出したり保存したりするアドレス。内部アドレスは元の file:// に戻す</summary>
    public static string PageUrl(this CoreWebView2 core) => ToPageUrl(core.Source);

    /// <summary>PDF ビューアーのアドレスは、元の PDF のアドレスに直す</summary>
    public static string ToPageUrl(string url)
    {
        const string prefix = Host + "local/";
        int i = url.IndexOf("?f=", StringComparison.Ordinal);
        return url.StartsWith(prefix, StringComparison.Ordinal) && i > 0 ? Uri.UnescapeDataString(url[(i + 3)..].Split('#')[0]) : url;
    }

    /// <summary>WebView ごとに1回だけ取り付ける。print は呼ぶたびに差し替える（タブが別ウィンドウへ移るため）</summary>
    public static void Attach(CoreWebView2 core, Action print, Func<double> zoom, Action? find = null)
    {
        if (States.TryGetValue(core, out var old)) { old.Print = print; old.Zoom = zoom; old.Find = find; return; }
        var state = new State { Print = print, Zoom = zoom, Find = find };
        States.Add(core, state);

        Cores.Add(new WeakReference<CoreWebView2>(core));
        AsyncHandler.Run(async () => await AddScrollBar(core, state), "PdfViewerHost.ScrollBar");
        core.AddWebResourceRequestedFilter(Host + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!e.Request.Uri.StartsWith(Host, StringComparison.Ordinal)) return;
            try
            {
                var uri = new Uri(e.Request.Uri);
                if (LocalFile(state, uri) is { } file)
                {
                    // 大きなファイルでも画面が固まらないように、読み込みは裏で行う
                    var deferral = e.GetDeferral();
                    AsyncHandler.Run(() => RespondLocal(core, state, uri, file, e, deferral), "PdfViewerHost.Local");
                }
                else if (Respond(core, state, uri) is { } r) e.Response = r;
            }
            catch (Exception ex) { Program.LogIgnored("PdfViewerHost.Respond", ex); }
        };
        core.GetDevToolsProtocolEventReceiver("Fetch.requestPaused").DevToolsProtocolEventReceived += (_, e) =>
        {
            string json = e.ParameterObjectAsJson;
            AsyncHandler.Run(() => OnPaused(core, state, json), "PdfViewerHost.OnPaused");
        };
        // file:// は Fetch で横取りできないので、移動を止めて内部アドレスのビューワーを開く
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || !u.IsFile
                || !u.LocalPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || !File.Exists(u.LocalPath)
                || new FileInfo(u.LocalPath).Length > MaxViewerBytes) return;
            e.Cancel = true;
            state.Allowed.Add(e.Uri);   // Web ページは file:// へ移動できないので、ここに来たものだけを開ける
            string internalUrl = Host + "local/" + Uri.EscapeDataString(Path.GetFileName(u.LocalPath)) + "?f=" + Uri.EscapeDataString(e.Uri);
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() => core.Navigate(internalUrl));
        };
        AsyncHandler.Run(async () => await core.CallDevToolsProtocolMethodAsync("Fetch.enable",
            """{"patterns":[{"urlPattern":"*","resourceType":"Document","requestStage":"Response"}]}"""), "PdfViewerHost.Enable");
    }

    /// <summary>PDF の中身を預かって、それを表示するビューワーの HTML を返す</summary>
    private static string Page(State state, byte[] bytes)
    {
        string token = Guid.NewGuid().ToString("N");
        state.Data[token] = bytes;
        state.Order.Enqueue(token);
        state.Tokens.Enqueue(token);
        while (state.Tokens.Count > 100) state.Tokens.Dequeue();
        // 3件まで、かつ合計が上限まで（いま表示する分は残す）
        while (state.Order.Count > 3 || (state.Order.Count > 1 && state.Data.Values.Sum(v => (long)v.Length) > MaxViewerBytes))
            state.Data.Remove(state.Order.Dequeue());
        // スクロールバーの CSS は取り除く（テーマ色を入れたものを ScrollBarScript が付ける）
        string html = Encoding.UTF8.GetString(Resource("viewer.html"));
        int a = html.IndexOf(ScrollBarMark, StringComparison.Ordinal);
        return html.Remove(a, html.IndexOf("</style>", a, StringComparison.Ordinal) - a).Replace("__TOKEN__", token).Replace("</style>", MetroCss() + "</style>");
    }

    /// <summary>MetroUI テーマのときのビューワーの見た目（白と薄いグレーの平らな面に、アクセント色）</summary>
    private static string MetroCss()
    {
        if (ThemeManager.CurrentAccent is not { } accent) return "";
        var a = "#" + accent;
        return "\nbody{background:#e6e6e6;font-family:'Segoe UI','Yu Gothic UI',sans-serif}"
            + "#bar,#side{background:#f2f2f2;border-color:#dadada;color:#222}"
            + "button,input{border-color:transparent;color:#222}input{border-color:#ababab}input:focus{outline:0;border-color:" + a + "}"
            + "button:hover{background:#d4d4d4}button:active{background:" + a + ";color:#fff}"
            + ".sep{background:#c6c6c6}"
            + "#imgMenu,#pdfsearch{background:#fff;border-color:#c6c6c6;color:#222}#imgMenu button{border-color:#e1e1e1}"
            + ".th{color:#444}.th div{border-color:#c6c6c6}.th.on{background:" + a + ";color:#fff}\n";
    }

    private static async Task OnPaused(CoreWebView2 core, State state, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var p = doc.RootElement;
        string id = p.GetProperty("requestId").GetString()!;
        string idJson = JsonSerializer.Serialize(new { requestId = id });
        bool fulfilled = false;   // 応答を返し終えたら、もう続行（continueRequest）はしない
        try
        {
            string type = "", disposition = "";
            long length = 0;
            var original = new List<(string Name, string Value)>();
            if (p.TryGetProperty("responseHeaders", out var headers))
                foreach (var h in headers.EnumerateArray())
                {
                    string n = h.GetProperty("name").GetString()!.ToLowerInvariant();
                    original.Add((n, h.GetProperty("value").GetString()!));
                    if (n == "content-type") type = h.GetProperty("value").GetString()!.Trim().ToLowerInvariant();
                    if (n == "content-length") long.TryParse(h.GetProperty("value").GetString(), out length);
                    if (n == "content-disposition") disposition = h.GetProperty("value").GetString()!.Trim().ToLowerInvariant();
                }
            // ダウンロード指定（attachment）の PDF は、これまでどおりダウンロードする
            if (p.TryGetProperty("responseStatusCode", out var code) && code.GetInt32() == 200
                && type.StartsWith("application/pdf") && !disposition.StartsWith("attachment") && length <= MaxViewerBytes)
            {
                string body = await core.CallDevToolsProtocolMethodAsync("Fetch.getResponseBody", idJson);
                using var b = JsonDocument.Parse(body);
                string text = b.RootElement.GetProperty("body").GetString()!;
                bool base64 = b.RootElement.GetProperty("base64Encoded").GetBoolean();
                // 大きさが知らされていなかったときは、受け取ったあとで確かめる（大きければ、そのまま続行する）
                if (text.Length <= (base64 ? (MaxViewerBytes + 2) / 3 * 4 : MaxViewerBytes))
                {
                    string html = Page(state, base64 ? Convert.FromBase64String(text) : Encoding.UTF8.GetBytes(text));

                    await core.CallDevToolsProtocolMethodAsync("Fetch.fulfillRequest", JsonSerializer.Serialize(new
                    {
                        requestId = id,
                        responseCode = 200,
                        responseHeaders = ViewerHeaders(original),
                        body = Convert.ToBase64String(Encoding.UTF8.GetBytes(html)),
                    }));
                    fulfilled = true;
                    state.Url = p.GetProperty("request").GetProperty("url").GetString();
                    return;
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("PdfViewerHost.OnPaused", ex); }
        if (fulfilled) return;
        // 待っている間にページ移動・タブを閉じるなどで要求がもう無効なことがある（その場合の失敗は不具合ではない）
        try { await core.CallDevToolsProtocolMethodAsync("Fetch.continueRequest", idJson); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ObjectDisposedException
                                       or System.Runtime.InteropServices.COMException or NullReferenceException)
        {
            Program.LogIgnored("PdfViewerHost.OnPaused.Continue", ex);
        }
    }

    /// <summary>
    /// ビューワーの応答ヘッダー。元の応答の、埋め込みの制限やサンドボックスなどの安全のための指定を引き継ぐ。
    /// CSP は、読み込み元を絞る指定まで引き継ぐとビューワーが動かないので、それ以外のものを引き継ぐ
    /// </summary>
    private static object[] ViewerHeaders(List<(string Name, string Value)> original)
    {
        var result = new List<object> { new { name = "Content-Type", value = "text/html; charset=utf-8" } };
        foreach (var (name, value) in original)
        {
            if (name is "x-frame-options" or "referrer-policy" or "strict-transport-security" or "cache-control" or "pragma" or "expires"
                or "permissions-policy" or "cross-origin-opener-policy" or "cross-origin-embedder-policy" or "cross-origin-resource-policy")
                result.Add(new { name, value });
            if (name != "content-security-policy") continue;
            foreach (var policy in value.Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kept = new List<string>();
                foreach (var directive in policy.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var words = directive.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                    if (words.Count == 0) continue;
                    var key = words[0].ToLowerInvariant();
                    if (key == "sandbox")
                    {
                        // ビューワー自身のスクリプトと、保存ボタンに必要な分だけは許す（allow-same-origin は足さない）
                        foreach (var need in new[] { "allow-scripts", "allow-downloads" })
                            if (!words.Contains(need, StringComparer.OrdinalIgnoreCase)) words.Add(need);
                        kept.Add(string.Join(' ', words));
                    }
                    else if (key is "frame-ancestors" or "form-action" or "base-uri" or "upgrade-insecure-requests" or "block-all-mixed-content")
                        kept.Add(directive);
                }
                if (kept.Count > 0) result.Add(new { name = "Content-Security-Policy", value = string.Join("; ", kept) });
            }
        }
        return result.ToArray();
    }

    /// <summary>ローカルの PDF を開く要求なら、そのアドレス（file://）を返す。開くことを許していないものは null</summary>
    private static string? LocalFile(State state, Uri uri)
    {
        if (!uri.AbsolutePath.TrimStart('/').StartsWith("local/") || !uri.Query.StartsWith("?f=")) return null;
        string file = Uri.UnescapeDataString(uri.Query[3..]);
        return state.Allowed.Contains(file) ? file : null;
    }

    private static async Task RespondLocal(CoreWebView2 core, State state, Uri uri, string file,
        CoreWebView2WebResourceRequestedEventArgs e, CoreWebView2Deferral deferral)
    {
        try
        {
            byte[] bytes = await Task.Run(() => File.ReadAllBytes(new Uri(file).LocalPath));
            byte[] html = Encoding.UTF8.GetBytes(Page(state, bytes));
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(html), 200, "OK", "Content-Type: text/html; charset=utf-8");
            state.Url = uri.AbsoluteUri;
        }
        catch (Exception ex) { Program.LogIgnored("PdfViewerHost.Respond", ex); }
        finally
        {
            // 読み込み中にタブが閉じられていると失敗することがある
            try { deferral.Complete(); } catch (Exception ex) { Program.LogIgnored("PdfViewerHost.Respond", ex); }
        }
    }

    private static CoreWebView2WebResourceResponse? Respond(CoreWebView2 core, State state, Uri uri)
    {
        string path = uri.AbsolutePath.TrimStart('/');
        // ビューワー以外からの要求には何も返さない（NetCompass だと見分けられないように、ふつうの「つながらない」にする）
        int slash = path.IndexOf('/');
        if (slash < 0 || !state.Tokens.Contains(path[..slash])) return null;
        path = path[(slash + 1)..];
        byte[]? bytes = null;
        string? dataToken = null;
        if (path.StartsWith("data/"))
        {
            dataToken = path[5..];
            state.Data.TryGetValue(dataToken, out bytes);
        }
        else if (path.StartsWith("lib/"))
        {
            string entryName = path[4..];
            bytes = PdfJsFiles.GetOrAdd(entryName, name => new Lazy<byte[]?>(() =>
            {
                using var zip = new ZipArchive(new MemoryStream(PdfJsArchive.Value, writable: false), ZipArchiveMode.Read);
                if (zip.GetEntry(name) is not { } entry) return null;
                using var stream = entry.Open();
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }
        else if (path == "cmd/zoom")
        {
            double z = state.Zoom?.Invoke() ?? 1;
            bytes = Encoding.UTF8.GetBytes(z.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else if (path == "cmd/find")
        {
            // アプリ本体の検索バーを開く。開けない窓（ポップアップなど）には 0 を返し、ビューワー内の簡易検索欄にしてもらう
            bool ok = state.Find != null && IsViewing(core);
            if (ok) System.Windows.Application.Current.Dispatcher.BeginInvoke(() => state.Find?.Invoke());
            bytes = Encoding.UTF8.GetBytes(ok ? "1" : "0");
        }
        else if (path == "cmd/print" && IsViewing(core))
        {
            // イベントの中でモーダル画面を開かないように、後で呼ぶ
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() => state.Print?.Invoke());
            bytes = [];
        }
        string mime = path.EndsWith(".js") || path.EndsWith(".mjs") ? "text/javascript"
            : path.EndsWith(".wasm") ? "application/wasm" : "application/octet-stream";
        var response = core.Environment.CreateWebResourceResponse(bytes == null ? null : new MemoryStream(bytes, writable: false),
            bytes == null ? 404 : 200, bytes == null ? "Not Found" : "OK",
            "Content-Type: " + mime + "\r\nAccess-Control-Allow-Origin: *");
        // PDF 本体は一度だけ配信する。応答ストリームが bytes を保持するため、辞書側の参照は外す。
        if (dataToken != null) state.Data.Remove(dataToken);
        return response;
    }

    /// <summary>Web ページと PDF ビューワーに共通のスクロールバー（形は viewer.html の1か所）。
    /// main はページ本体用（今のテーマの色）、そうでなければ中の欄・フレーム用（IE11 風の灰色）</summary>
    private static string ScrollBarCss(bool main)
    {
        string html = Encoding.UTF8.GetString(Resource("viewer.html"));
        int a = html.IndexOf(ScrollBarMark, StringComparison.Ordinal);
        string css = html[a..html.IndexOf("</style>", a, StringComparison.Ordinal)];
        // クラシックグレーの2つは、灰色の面に立体の枠を付ける
        bool classic = ThemeManager.Current is "Classic" or "Win2000";
        // クラシックグレー以外は IE11 の色（薄いグレーの溝・つまみ、枠なし）で、目立たないようにする
        bool dark = ThemeManager.Current == "Dark";
        (string, string)[] colors = main && classic
            ? new[]
            {
                ("TRACK", "F7F9FC"), ("FACE", "EEF2F8"), ("BORDER", "7F8FA9"), ("HOVER", "EEF2F8"),
                ("PRESS", "DDE4F0"), ("ARROW", "26364F"), ("GRIP", "26364F"),
            }
            : dark
            ? new[] { ("TRACK", "2C2C2C"), ("FACE", "5F5F5F"), ("BORDER", "5F5F5F"), ("HOVER", "7A7A7A"), ("PRESS", "969696"), ("ARROW", "C8C8C8"), ("GRIP", "A8A8A8") }
            : new[] { ("TRACK", "F0F0F0"), ("FACE", "CDCDCD"), ("BORDER", "CDCDCD"), ("HOVER", "A6A6A6"), ("PRESS", "8A8A8A"), ("ARROW", "606060"), ("GRIP", "8A8A8A") };
        foreach (var (name, color) in colors)
            css = css.Replace("__" + name + "__", main && classic ? ThemeManager.MapHex(color) : color);   // IE11・ダークの色はそのまま使う
        // 矢印のボタンは、IE11 と同じく溝の色にする
        if (!(main && classic))
        {
            string b = "::-webkit-scrollbar-button:single-button";
            css += b + "{background-color:#" + (dark ? "2C2C2C;border-color:#2C2C2C}" : "F0F0F0;border-color:#F0F0F0}")
                 + b + ":hover{background-color:#" + (dark ? "444444}" : "DADADA}")
                 + b + ":active{background-color:#" + (dark ? "7A7A7A}" : "A6A6A6}");
        }
        if (main && classic)
            css += "::-webkit-scrollbar-thumb,::-webkit-scrollbar-button:single-button{box-shadow:inset 1px 1px #fff,inset -1px -1px #808080}";
        // ページ本体だけに当てる。上の「全部」の指定があると Chromium は本体の見た目を body から取るので、html と body の両方に付ける
        return main ? css.Replace("::-webkit-scrollbar", "html::-webkit-scrollbar")
            + css.Replace("::-webkit-scrollbar", "body::-webkit-scrollbar") : css;
    }

    /// <summary>adoptedStyleSheets は CSP に止められない。2回目からは同じシートの中身を差し替える。
    /// フレームの中には、本体用の色を付けない</summary>
    private static string ScrollBarScript() =>
        "(() => { try { const k = Symbol.for('nc-scrollbar'); let s = window[k]; "
        + "if (!s) { s = window[k] = new CSSStyleSheet(); document.adoptedStyleSheets = [...document.adoptedStyleSheets, s]; } "
        // @layer に入れて、サイトが自分で指定したスクロールバーはそのまま活かす
        + "s.replaceSync('@layer nc-scrollbar {' + " + JsonSerializer.Serialize(ScrollBarCss(false))
        + " + (window === window.top ? " + JsonSerializer.Serialize(ScrollBarCss(true)) + " : '') + '}'); } catch (e) {} })();";

    private static async Task AddScrollBar(CoreWebView2 core, State state)
    {
        string? old = state.ScrollBarId;
        string script = ScrollBarScript();
        state.ScrollBarId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
        if (old != null) core.RemoveScriptToExecuteOnDocumentCreated(old);
        await core.ExecuteScriptAsync(script);   // 表示中のページにもすぐ反映する
    }

    /// <summary>テーマを切り替えたら、開いているタブのスクロールバーも塗り直す</summary>
    private static void RepaintScrollBars()
    {
        foreach (var reference in Cores.ToArray())
        {
            if (reference.TryGetTarget(out var core) && States.TryGetValue(core, out var state))
                AsyncHandler.Run(async () =>
                {
                    try { await AddScrollBar(core, state); }
                    catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { Cores.Remove(reference); }   // 閉じたタブ（正常）
                    catch (Exception ex) { Cores.Remove(reference); Program.LogIgnored("PdfViewerHost.Repaint", ex); }
                }, "PdfViewerHost.Repaint");
            else Cores.Remove(reference);
        }
    }

    private static byte[] Resource(string name)
    {
        using var s = typeof(PdfViewerHost).Assembly.GetManifestResourceStream(name)!;
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
