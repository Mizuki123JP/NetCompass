using System.IO;
using System.Net.Http;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// 画像・動画・音声を右クリックしたときのメニュー項目（画像：新しいタブで開く・名前を付けて保存・コピー・リンクをコピー／動画・音声：新しいタブで開く・名前を付けて保存・リンクをコピー）。
/// 保存・コピーは、WebView2 が持っている本来の機能があればそれを呼び、無いときだけ、アドレスから取得して行う
/// </summary>
public partial class MainWindow
{
    private static readonly HttpClient MediaHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private const long MaxMediaBytes = 200L * 1024 * 1024;   // 取得して保存・コピーする大きさの上限（大きすぎるファイルでメモリを使いすぎないように）

    /// <summary>右クリックしたメディアの項目を、メニューに足す。native は WebView2 本来の機能を呼ぶ関数（見つからなければ、fallback を使う）</summary>
    private void AddMediaMenuItems(CoreWebView2ContextMenuTarget t, CoreWebView2 core, string? foundSrc,
        Action<string, Action, string, bool> add, Action<string, Action?, string[]> native)
    {
        string src = !string.IsNullOrEmpty(foundSrc) ? foundSrc : (t.HasSourceUri ? (t.SourceUri ?? "") : "");
        bool canOpen = UrlHelper.CanOpenMedia(src, core.PageUrl()) && !src.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);
        bool canFetch = src.StartsWith("http", StringComparison.OrdinalIgnoreCase) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
        var referer = core.PageUrl();
        var ua = "";
        try { ua = core.Settings.UserAgent; } catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.UserAgent", ex); }

        switch (t.Kind)
        {
            case CoreWebView2ContextMenuTargetKind.Image:
                add("新しいタブで画像を開く", () => _ = AddTabAsync(src), "", canOpen);
                native("名前を付けて画像を保存", canFetch ? () => _ = SaveMediaFromUrlAsync(src, referer, ua, "画像") : null, new[] { "saveImageAs" });
                native("画像をコピー", canFetch ? () => _ = CopyImageFromUrlAsync(src, referer, ua) : null, new[] { "copyImage" });
                add("画像リンクをコピー", () => CopyMediaLink(src), "", src.Length > 0);
                break;
            case CoreWebView2ContextMenuTargetKind.Video:
                add("新しいタブで動画を開く", () => _ = AddTabAsync(src), "", canOpen);
                native("名前を付けて動画を保存", canFetch ? () => _ = SaveMediaFromUrlAsync(src, referer, ua, "動画") : null, new[] { "saveVideoAs" });
                add("動画リンクをコピー", () => CopyMediaLink(src), "", src.Length > 0);
                break;
            case CoreWebView2ContextMenuTargetKind.Audio:
                add("新しいタブで音声を開く", () => _ = AddTabAsync(src), "", canOpen);
                native("名前を付けて音声を保存", canFetch ? () => _ = SaveMediaFromUrlAsync(src, referer, ua, "音声") : null, new[] { "saveAudioAs" });
                add("音声リンクをコピー", () => CopyMediaLink(src), "", src.Length > 0);
                break;
        }
    }

    /// <summary>
    /// WebView2 がメディアのアドレスを教えてくれないことがあるので、右クリックした位置にある画像・動画・音声のアドレスを、ページ側で調べる。
    /// 手前の要素から順に見て、img・video・audio、または背景画像（CSS の background-image）を探す。見つからなければ null。
    /// 右クリックの位置は画面の実ピクセルなので、ページの表示倍率（devicePixelRatio）で割って、ページの座標に直す
    /// </summary>
    private static async Task<string?> FindMediaUrlAsync(CoreWebView2 core, System.Drawing.Point loc)
    {
        try
        {
            var x = loc.X.ToString(CultureInfo.InvariantCulture);
            var y = loc.Y.ToString(CultureInfo.InvariantCulture);
            var js = "(function(px,py){"
                + "function abs(u){try{return new URL(u,document.baseURI).href}catch(e){return ''}}"
                + "function pick(x,y){var els=document.elementsFromPoint(x,y);"
                + "for(var i=0;i<els.length&&i<12;i++){var el=els[i],tn=el.tagName;"
                + "if(tn==='IMG'||tn==='VIDEO'||tn==='AUDIO'){var u=el.currentSrc||el.src;if(u)return abs(u);}"
                + "var bg=getComputedStyle(el).backgroundImage;var m=/url\\([\"']?(.*?)[\"']?\\)/.exec(bg||'');if(m&&m[1])return abs(m[1]);}"
                + "return '';}"
                + "var r=window.devicePixelRatio||1;return pick(px/r,py/r)||pick(px,py);"
                + "})(" + x + "," + y + ")";
            var json = await core.ExecuteScriptAsync(js);
            var url = JsonSerializer.Deserialize<string>(json);
            return string.IsNullOrEmpty(url) ? null : url;
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.FindMediaUrlAsync", ex); return null; }
    }

    /// <summary>
    /// メディアのアドレスをクリップボードに入れる。メニューが閉じた直後はクリップボードが使えないことがあるので、少し待ってから入れ、
    /// 本当に入ったかを読み直して確かめる（入っていなければ、何度かやり直す）
    /// </summary>
    private void CopyMediaLink(string src) => AsyncHandler.Run(async () =>
    {
        if (src.Length == 0) return;
        try
        {
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    Clipboard.SetDataObject(src, true);   // true：アプリを閉じても残す（内部で数回やり直す）
                    if (Clipboard.GetText() == src) { StatusText.Text = "リンクをコピーしました"; return; }
                }
                catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.CopyMediaLink", ex); }
                await Task.Delay(100);
            }
            StatusText.Text = "リンクをコピーできませんでした（クリップボードを別のアプリが使っているかもしれません）";
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.CopyMediaLink2", ex); StatusText.Text = "リンクをコピーできませんでした"; }
    }, "MainWindow.CopyMediaLink");

    /// <summary>アドレスから中身を取得する（http(s) と data: だけ。大きすぎるときは取得しない）</summary>
    private static async Task<byte[]?> FetchMediaAsync(string url, string? referer, string? ua)
    {
        try
        {
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int i = url.IndexOf(',');
                if (i < 0) return null;
                var body = url.Substring(i + 1);
                return url.Substring(0, i).Contains(";base64", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(Uri.UnescapeDataString(body))
                    : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
            }
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(ua)) req.Headers.TryAddWithoutValidation("User-Agent", ua);
            if (Uri.TryCreate(referer, UriKind.Absolute, out var r) && r.Scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase)) req.Headers.Referrer = r;
            using var resp = await MediaHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength > MaxMediaBytes) return null;
            return await resp.Content.ReadAsByteArrayAsync();
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.FetchMediaAsync", ex); return null; }
    }

    private async Task SaveMediaFromUrlAsync(string url, string? referer, string? ua, string word)
    {
        StatusText.Text = word + "を取得しています...";
        var bytes = await FetchMediaAsync(url, referer, ua);
        if (bytes == null) { StatusText.Text = word + "を取得できませんでした"; return; }
        string name = "";
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileName(Uri.UnescapeDataString(u.AbsolutePath));
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.SaveName", ex); }
        name = FileNames.Clean(name);
        if (name.Length == 0) name = word == "画像" ? "image" : word == "動画" ? "video" : "audio";
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = "すべてのファイル|*.*", Title = "名前を付けて" + word + "を保存" };
        if (dlg.ShowDialog(this) != true) { StatusText.Text = ""; return; }
        try { await Task.Run(() => JsonFile.WriteAtomic(dlg.FileName, bytes)); StatusText.Text = word + "を保存しました"; }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.SaveMedia", ex); StatusText.Text = word + "を保存できませんでした"; }
    }

    private async Task CopyImageFromUrlAsync(string url, string? referer, string? ua)
    {
        var bytes = await FetchMediaAsync(url, referer, ua);
        if (bytes == null) { StatusText.Text = "画像を取得できませんでした"; return; }
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            Clipboard.SetImage(bmp);
            StatusText.Text = "画像をコピーしました";
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.CopyImage", ex); StatusText.Text = "画像をコピーできませんでした"; }
    }
}
