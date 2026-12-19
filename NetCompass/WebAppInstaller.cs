using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>インストールの前に、ページと manifest から集めたアプリの情報</summary>
public class WebAppInfo
{
    public string Name = "";
    public string StartUrl = "";
    public string Scope = "";
    public string ThemeColor = "";
    /// <summary>ページに Web アプリ マニフェストがあったか（無いサイトも、ページのアドレスを開始ページにしてインストールできる）</summary>
    public bool HasManifest;
    /// <summary>アイコンの候補（よさそうな順）</summary>
    public List<string> IconUrls = new();
}

/// <summary>
/// サイトをアプリ（PWA）としてインストールする仕組み。
///  ・ページの Web アプリ マニフェスト（name / short_name / start_url / scope / theme_color / icons）を読む。
///    マニフェストが無いサイトでも、ページのタイトルとアドレス・アイコンでインストールできる（Chrome の「ショートカットを作成」と同じ）
///  ・アイコンは ICO（16/32/48/256）にして保存し、スタートメニューとデスクトップに「NetCompass.exe --app=ID」のショートカットを作る
///  ・アプリは、通常のタブと同じプロファイルで開く（ログインの状態・Cookie はブラウザーと共通）
///  ・サービスワーカーによるオフライン動作・プッシュ通知は、WebView2 がサイトの作りどおりに動かす（NetCompass 側では何もしない）
/// </summary>
public static class WebAppInstaller
{
    // 転送は自分でたどる（転送先ごとに、社内ネットワークなどへ向かっていないかを確かめるため）
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    private const int MaxRedirects = 5;
    private const long MaxManifestBytes = 1024 * 1024;
    private const long MaxIconBytes = 5 * 1024 * 1024;
    private const string StartMenuFolder = "NetCompass アプリ";

    public static string AppUserModelId(string id) => "NetCompass.WebApp." + id;

    public static string CleanName(string? name)
    {
        var s = (name ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length > 60 ? s[..60] : s;
    }

    /// <summary>ショートカットのファイル名に使えない文字を置き換える</summary>
    private static string FileSafe(string name)
    {
        var s = FileNames.Clean(name);
        return s.Length == 0 ? "NetCompass アプリ" : s;
    }

    public static string StartMenuPath(string name) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), StartMenuFolder, FileSafe(name) + ".lnk");

    public static string DesktopPath(string name) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), FileSafe(name) + ".lnk");

    // ───────── 情報を集める ─────────

    private const string CollectScript = """
        (() => {
          const q = s => document.querySelector(s);
          const m = q('link[rel~="manifest"]');
          const icons = [...document.querySelectorAll('link[rel~="icon"], link[rel~="apple-touch-icon"]')]
            .map(l => ({ href: l.href, sizes: (l.sizes && l.sizes.value) || '', type: l.type || '', apple: /apple-touch-icon/i.test(l.rel) }));
          return {
            url: location.href,
            title: document.title || '',
            manifest: m ? m.href : '',
            theme: (q('meta[name="theme-color"]') || {}).content || '',
            appName: (q('meta[name="application-name"]') || {}).content
                     || (q('meta[name="apple-mobile-web-app-title"]') || {}).content || '',
            icons
          };
        })()
        """;

    public static async Task<WebAppInfo> CollectAsync(CoreWebView2 core)
    {
        var info = new WebAppInfo();
        var raw = await core.ExecuteScriptAsync(CollectScript);
        using var doc = JsonDocument.Parse(raw);
        var r = doc.RootElement;
        string pageUrl = Str(r, "url") ?? core.PageUrl();
        var pageUri = new Uri(pageUrl);
        info.StartUrl = pageUrl;
        info.Scope = new Uri(pageUri, "/").AbsoluteUri;
        info.Name = FirstNonEmpty(Str(r, "appName"), Str(r, "title"), pageUri.Host);
        info.ThemeColor = NormalizeColor(Str(r, "theme"));

        // ページの <link rel="icon"> など（manifest のアイコンより後ろの候補）
        var linkIcons = new List<(string url, int size, bool apple)>();
        if (r.TryGetProperty("icons", out var li) && li.ValueKind == JsonValueKind.Array)
            foreach (var i in li.EnumerateArray())
            {
                var href = Str(i, "href");
                if (string.IsNullOrEmpty(href) || IsSvg(href, Str(i, "type"))) continue;
                linkIcons.Add((href, MaxSize(Str(i, "sizes")), i.TryGetProperty("apple", out var a) && a.ValueKind == JsonValueKind.True));
            }

        var manifestUrl = Str(r, "manifest");
        if (!string.IsNullOrEmpty(manifestUrl))
        {
            try { await ReadManifestAsync(manifestUrl, pageUri, info); }
            catch (Exception ex) { Program.LogIgnored("WebAppInstaller.ReadManifest", ex); }   // 読めなくても、ページの情報でインストールできる
        }

        // 小さすぎるアイコンより、apple-touch-icon（180px が多い）を先に使う
        foreach (var (url, _, _) in linkIcons.OrderByDescending(x => x.size > 0 ? x.size : (x.apple ? 180 : 16)))
            if (!info.IconUrls.Contains(url)) info.IconUrls.Add(url);
        var fav = new Uri(pageUri, "/favicon.ico").AbsoluteUri;
        if (!info.IconUrls.Contains(fav)) info.IconUrls.Add(fav);
        return info;
    }

    private static async Task ReadManifestAsync(string manifestUrl, Uri pageUri, WebAppInfo info)
    {
        var mUri = new Uri(manifestUrl);
        if (mUri.Scheme != Uri.UriSchemeHttps && mUri.Scheme != Uri.UriSchemeHttp) return;
        var bytes = await FetchLimitedAsync(mUri, pageUri, MaxManifestBytes);
        if (bytes == null) return;
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var m = doc.RootElement;
        if (m.ValueKind != JsonValueKind.Object) return;
        info.HasManifest = true;

        var name = FirstNonEmpty(Str(m, "short_name"), Str(m, "name"));
        // name が30文字以内なら name を、長ければ short_name を使う（ショートカットの名前に向くため）
        var longName = Str(m, "name");
        if (!string.IsNullOrEmpty(longName) && longName.Length <= 30) name = longName;
        if (!string.IsNullOrEmpty(name)) info.Name = name;

        // start_url と scope は、manifest のアドレスを基準に解決する。ページと別のオリジンなら使わない（仕様どおり）
        var start = Str(m, "start_url");
        if (!string.IsNullOrEmpty(start) && Uri.TryCreate(mUri, start, out var su) && SameOrigin(su, pageUri))
            info.StartUrl = su.AbsoluteUri;
        var startUri = new Uri(info.StartUrl);
        var scope = Str(m, "scope");
        if (!string.IsNullOrEmpty(scope) && Uri.TryCreate(mUri, scope, out var sc) && SameOrigin(sc, startUri))
            info.Scope = sc.AbsoluteUri;
        else
            info.Scope = new Uri(startUri, ".").AbsoluteUri;   // 既定は start_url のあるフォルダー
        // 開始ページが範囲の外になる指定は、範囲をサイト全体にする
        if (!startUri.AbsoluteUri.StartsWith(info.Scope, StringComparison.Ordinal)) info.Scope = new Uri(startUri, "/").AbsoluteUri;

        var theme = NormalizeColor(Str(m, "theme_color"));
        if (theme.Length > 0) info.ThemeColor = theme;

        if (m.TryGetProperty("icons", out var icons) && icons.ValueKind == JsonValueKind.Array)
        {
            var list = new List<(string url, int size, bool any)>();
            foreach (var i in icons.EnumerateArray())
            {
                var src = Str(i, "src");
                if (string.IsNullOrEmpty(src) || !Uri.TryCreate(mUri, src, out var iu)) continue;
                if (IsSvg(iu.AbsoluteUri, Str(i, "type"))) continue;   // SVG は WPF で読めない
                var purpose = (Str(i, "purpose") ?? "any").ToLowerInvariant();
                bool any = purpose.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("any") || purpose.Trim().Length == 0;
                if (!any && !purpose.Contains("maskable")) continue;   // monochrome だけのアイコンは使わない
                list.Add((iu.AbsoluteUri, MaxSize(Str(i, "sizes")), any));
            }
            // purpose が any のものを優先し、その中で大きい順（ただし 512 を超える巨大な画像は後ろへ）
            foreach (var x in list.OrderByDescending(x => x.any).ThenByDescending(x => x.size is > 0 and <= 512 ? x.size : x.size > 512 ? 100 : 1))
                info.IconUrls.Add(x.url);
        }
    }

    private static bool SameOrigin(Uri a, Uri b)
        => string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
           && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    private static bool IsSvg(string url, string? type)
        => (type ?? "").Contains("svg", StringComparison.OrdinalIgnoreCase)
           || url.Split('?', '#')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
           || url.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase);

    /// <summary>"16x16 192x192" のような sizes の中で一番大きい辺。"any" は 512 とみなす</summary>
    private static int MaxSize(string? sizes)
    {
        int max = 0;
        foreach (var part in (sizes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("any", StringComparison.OrdinalIgnoreCase)) { max = Math.Max(max, 512); continue; }
            var xy = part.ToLowerInvariant().Split('x');
            if (xy.Length == 2 && int.TryParse(xy[0], out var w)) max = Math.Max(max, w);
        }
        return max;
    }

    private static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;

    private static string FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    /// <summary>色の指定を #RRGGBB にそろえる（読めないものは空）</summary>
    public static string NormalizeColor(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        try
        {
            if (ColorConverter.ConvertFromString(s.Trim()) is Color c) return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch (Exception) { }
        return "";
    }

    // ───────── ページが指定したアドレスの取得 ─────────

    /// <summary>
    /// ページが指定した manifest・アイコンのアドレスを取得する。
    ///  ・自分の PC・社内ネットワーク（ループバック・プライベートアドレスなど）宛ては取りにいかない（ページから社内の機器へ要求を出させないため）。
    ///    ただし、ページ自身と同じホストのもの（社内サイトを開いているとき）は許す
    ///  ・転送は自分でたどり、転送先も同じ確認をする
    ///  ・Content-Length が無い応答でも、読んだ量が上限を超えたら打ち切る
    /// 取得できない・上限を超えるときは null
    /// </summary>
    private static async Task<byte[]?> FetchLimitedAsync(Uri uri, Uri? origin, long maxBytes)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var cur = uri;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (cur.Scheme != Uri.UriSchemeHttps && cur.Scheme != Uri.UriSchemeHttp) return null;
            if (!(origin != null && cur.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase)) && !await IsPublicHostAsync(cur, cts.Token)) return null;
            using var res = await Http.GetAsync(cur, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            int code = (int)res.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308)
            {
                var loc = res.Headers.Location;
                if (loc == null) return null;
                cur = loc.IsAbsoluteUri ? loc : new Uri(cur, loc);
                continue;
            }
            if (!res.IsSuccessStatusCode) return null;
            if (res.Content.Headers.ContentLength > maxBytes) return null;
            using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buf.AsMemory(), cts.Token)) > 0)
            {
                if (ms.Length + n > maxBytes) return null;
                ms.Write(buf, 0, n);
            }
            return ms.ToArray();
        }
        return null;   // 転送が多すぎる
    }

    /// <summary>ホストが、インターネット上の公開アドレスだけを指しているか（名前は引いて、すべてのアドレスを確かめる）</summary>
    private static async Task<bool> IsPublicHostAsync(Uri u, CancellationToken ct)
    {
        try
        {
            var host = u.Host.Trim('[', ']');
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return false;
            var addrs = System.Net.IPAddress.TryParse(host, out var literal)
                ? new[] { literal }
                : await System.Net.Dns.GetHostAddressesAsync(host, ct);
            return addrs.Length > 0 && addrs.All(IsPublicAddress);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException)
        {
            Program.LogIgnored("WebAppInstaller.IsPublicHost", ex);
            return false;
        }
    }

    private static bool IsPublicAddress(System.Net.IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (System.Net.IPAddress.IsLoopback(a) || a.Equals(System.Net.IPAddress.Any) || a.Equals(System.Net.IPAddress.IPv6Any)) return false;
        if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6Multicast) return false;
            return (a.GetAddressBytes()[0] & 0xFE) != 0xFC;   // fc00::/7（ユニークローカル）
        }
        var b = a.GetAddressBytes();
        if (b.Length != 4) return false;
        return !(b[0] == 0 || b[0] == 10 || b[0] >= 224
                 || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)    // 100.64.0.0/10（共有アドレス）
                 || (b[0] == 169 && b[1] == 254)                  // リンクローカル（クラウドのメタデータ含む）
                 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                 || (b[0] == 192 && b[1] == 168));
    }

    // ───────── アイコン ─────────

    /// <summary>候補を順に読み込み、最初に読めたものを返す（WPF の画像。画面スレッドで呼ぶ）</summary>
    public static async Task<BitmapSource?> LoadIconAsync(IEnumerable<string> urls, Uri? pageUri = null)
    {
        foreach (var url in urls)
        {
            try
            {
                byte[] bytes;
                if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = url.IndexOf(',');
                    if (comma < 0 || !url[..comma].Contains(";base64", StringComparison.OrdinalIgnoreCase)) continue;
                    bytes = Convert.FromBase64String(url[(comma + 1)..]);
                }
                else
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)) continue;
                    var got = await FetchLimitedAsync(u, pageUri, MaxIconBytes);
                    if (got == null) continue;
                    bytes = got;
                }
                if (bytes.Length == 0 || bytes.Length > MaxIconBytes) continue;
                var dec = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var frame = dec.Frames.OrderByDescending(f => f.PixelWidth).First();
                if (frame.PixelWidth < 8) continue;
                frame.Freeze();
                return frame;
            }
            catch (Exception ex) { Program.LogIgnored("WebAppInstaller.LoadIcon", ex); }
        }
        return null;
    }

    /// <summary>画像を、16/32/48/256 の正方形（PNG）を入れた ICO ファイルの中身にする</summary>
    public static byte[] ToIco(BitmapSource src)
    {
        int[] sizes = { 16, 32, 48, 256 };
        // 256 未満は、古くからの BMP 形式で入れる（PNG のままだと読めない場面があり、本体のアイコンが代わりに出る）
        var pngs = sizes.Select(s => s < 256 ? ToDib(RenderPng(src, s)) : RenderPng(src, s)).ToList();
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((ushort)1); w.Write((ushort)32);
            w.Write((uint)pngs[i].Length);
            w.Write((uint)offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] ToDib(byte[] png)
    {
        var frame = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var bmp = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int size = bmp.PixelWidth, stride = size * 4;
        var pixels = new byte[stride * size];
        bmp.CopyPixels(pixels, stride, 0);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(40); w.Write(size); w.Write(size * 2); w.Write((ushort)1); w.Write((ushort)32);
        for (int i = 0; i < 6; i++) w.Write(0);
        for (int y = size - 1; y >= 0; y--) w.Write(pixels, y * stride, stride);   // 下の行から
        w.Write(new byte[(size + 31) / 32 * 4 * size]);                            // 透過は各点のアルファで表すので、マスクは空
        w.Flush();
        return ms.ToArray();
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);

    private static readonly HashSet<string> Repaired = new();

    /// <summary>インストール済みのアプリのアイコンとショートカットを作り直す（1回の起動につき、アプリごとに1回）。
    /// アイコンのファイルが無い・読めないときは、サイトから取り直す</summary>
    public static async Task RepairAsync(WebAppEntry app)
    {
        if (!Repaired.Add(app.Id)) return;
        try
        {
            var icon = LoadSavedIcon(app.Id) as BitmapSource;
            if (icon == null && Uri.TryCreate(app.StartUrl, UriKind.Absolute, out var start))
                icon = await LoadIconAsync(new[] { "/apple-touch-icon.png", "/favicon.ico" }.Select(p => new Uri(start, p).AbsoluteUri), start);
            if (icon == null) return;
            var path = WebAppStore.IconPath(app.Id);
            JsonFile.WriteAtomic(path, ToIco(icon));
            foreach (var link in new[] { StartMenuPath(app.Name), DesktopPath(app.Name) })
                if (File.Exists(link))
                    StartMenuShortcut.CreateLink(link, WebAppStore.ArgPrefix + app.Id, $"{app.Name}（NetCompass アプリ）", path, AppUserModelId(app.Id));
            SHChangeNotify(0x08000000 /* 関連付けの変更 = アイコンの読み直し */, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex) { Program.LogIgnored("WebAppInstaller.Repair", ex); }
    }

    private static byte[] RenderPng(BitmapSource src, int size)
    {
        double scale = Math.Min((double)size / src.PixelWidth, (double)size / src.PixelHeight);
        double w = src.PixelWidth * scale, h = src.PixelHeight * scale;
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
            dc.DrawImage(src, new Rect((size - w) / 2, (size - h) / 2, w, h));
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>保存したアプリのアイコンを読み込む（ファイルを掴んだままにしない）。無ければ null</summary>
    public static ImageSource? LoadSavedIcon(string id)
    {
        try
        {
            var path = WebAppStore.IconPath(id);
            if (!File.Exists(path)) return null;
            var dec = BitmapDecoder.Create(new MemoryStream(File.ReadAllBytes(path)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var f = dec.Frames.OrderByDescending(x => x.PixelWidth).First();
            f.Freeze();
            return f;
        }
        catch (Exception ex) { Program.LogIgnored("WebAppInstaller.LoadSavedIcon", ex); return null; }
    }

    // ───────── インストール・アンインストール ─────────

    /// <summary>アイコンとショートカットを作り、一覧に登録する。前の名前のショートカットは消す（名前を変えて入れ直したとき）</summary>
    public static void Install(WebAppEntry app, byte[]? icoBytes, bool startMenu, bool desktop, string? oldName)
    {
        var iconPath = WebAppStore.IconPath(app.Id);
        if (icoBytes != null) JsonFile.WriteAtomic(iconPath, icoBytes);
        if (!string.IsNullOrEmpty(oldName)) DeleteShortcuts(oldName);
        var args = WebAppStore.ArgPrefix + app.Id;
        var desc = $"{app.Name}（NetCompass アプリ）";
        var aumid = AppUserModelId(app.Id);
        if (startMenu) StartMenuShortcut.CreateLink(StartMenuPath(app.Name), args, desc, iconPath, aumid);
        if (desktop) StartMenuShortcut.CreateLink(DesktopPath(app.Name), args, desc, iconPath, aumid);
        WebAppStore.AddOrUpdate(app);
    }

    public static void Uninstall(WebAppEntry app)
    {
        foreach (var w in Application.Current.Windows.OfType<WebAppWindow>().Where(w => w.Entry.Id == app.Id).ToList())
            try { w.Close(); } catch (Exception ex) { Program.LogIgnored("WebAppInstaller.Uninstall", ex); }
        DeleteShortcuts(app.Name);
        WebAppStore.Remove(app.Id);
    }

    private static void DeleteShortcuts(string name)
    {
        foreach (var p in new[] { StartMenuPath(name), DesktopPath(name) })
            try { if (File.Exists(p)) File.Delete(p); } catch (Exception ex) { Program.LogIgnored("WebAppInstaller.DeleteShortcuts", ex); }
        try
        {
            var dir = Path.GetDirectoryName(StartMenuPath(name))!;
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception ex) { Program.LogIgnored("WebAppInstaller.DeleteShortcuts", ex); }
    }
}
