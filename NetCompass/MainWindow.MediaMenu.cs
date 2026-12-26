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
    // Cookie は使わない（このクライアントはアプリ全体で共通なので、覚えた Cookie が通常と Stealth をまたいで送られてしまう）。
    // 転送は自分でたどる（Referer を、転送先の宛先ごとに決め直すため）
    private static readonly HttpClient MediaHttp = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(30) };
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
                var data = url.Substring(0, i).Contains(";base64", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(Uri.UnescapeDataString(body))
                    : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
                return data.LongLength > MaxMediaBytes ? null : data;
            }
            if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || !IsHttp(target)) return null;
            bool hasReferer = Uri.TryCreate(referer, UriKind.Absolute, out var page) && IsHttp(page);
            for (int hop = 0; hop <= 10; hop++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, target);
                if (!string.IsNullOrEmpty(ua)) req.Headers.TryAddWithoutValidation("User-Agent", ua);
                // 別のサイトにはサイト名まで、https から http へは送らない（高速ダウンロードと同じ）
                var send = hasReferer ? FastDownloadProbe.RefererFor(referer!, target.AbsoluteUri) : "";
                if (send.Length > 0) req.Headers.TryAddWithoutValidation("Referer", send);
                using var resp = await MediaHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } location)
                {
                    var next = new Uri(target, location);
                    // http(s) 以外と、https から http への転送は、たどらない
                    if (!IsHttp(next) || (target.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)) return null;
                    target = next;
                    continue;
                }
                resp.EnsureSuccessStatusCode();
                if (resp.Content.Headers.ContentLength > MaxMediaBytes) return null;

                // Content-Length が無い（または正しくない）ことがあるので、読みながら合計を数える
                using var stream = await resp.Content.ReadAsStreamAsync();
                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(chunk)) > 0)
                {
                    if (buffer.Length + read > MaxMediaBytes) return null;
                    buffer.Write(chunk, 0, read);
                }
                return buffer.ToArray();
            }
            return null;   // 転送が多すぎる
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.FetchMediaAsync", ex); return null; }
    }

    private static bool IsHttp(Uri u) => u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps;

    /// <summary>
    /// 中身の先頭を見て、種類に合う拡張子を返す（先頭がいちばん普通の拡張子で、残りは同じ種類として認めるもの）。
    /// 分からなければ null。サーバーが知らせる種類やアドレスは、偽れるので使わない
    /// </summary>
    private static string[]? SniffMediaExtensions(byte[] d, string word)
    {
        bool At(int pos, string sig)
        {
            if (d.Length < pos + sig.Length) return false;
            for (int i = 0; i < sig.Length; i++)
                if (d[pos + i] != (byte)sig[i]) return false;
            return true;
        }

        if (At(0, "\u0089PNG")) return new[] { ".png", ".apng" };
        if (At(0, "\u00FF\u00D8\u00FF")) return new[] { ".jpg", ".jpeg", ".jfif" };
        if (At(0, "GIF87a") || At(0, "GIF89a")) return new[] { ".gif" };
        if (At(0, "RIFF") && At(8, "WEBP")) return new[] { ".webp" };
        if (At(0, "RIFF") && At(8, "WAVE")) return new[] { ".wav" };
        if (At(0, "RIFF") && At(8, "AVI ")) return new[] { ".avi" };
        if (At(0, "BM") && word == "画像") return new[] { ".bmp", ".dib" };
        if (At(0, "\0\0\u0001\0")) return new[] { ".ico" };
        if (At(4, "ftypavif") || At(4, "ftypavis")) return new[] { ".avif" };
        if (At(4, "ftypheic") || At(4, "ftypheix") || At(4, "ftypmif1")) return new[] { ".heic", ".heif" };
        if (At(4, "ftypM4A")) return new[] { ".m4a", ".mp4" };
        if (At(4, "ftypqt")) return new[] { ".mov" };
        if (At(4, "ftyp")) return word == "音声" ? new[] { ".m4a", ".mp4" } : new[] { ".mp4", ".m4v", ".m4a" };
        if (At(0, "\u001AE\u00DF\u00A3")) return new[] { ".webm", ".mkv", ".weba" };
        if (At(0, "OggS")) return new[] { ".ogg", ".oga", ".ogv", ".opus" };
        if (At(0, "fLaC")) return new[] { ".flac" };
        if (At(0, "ID3")) return new[] { ".mp3", ".aac" };
        if (d.Length > 1 && d[0] == 0xFF && (d[1] & 0xF6) == 0xF0) return new[] { ".aac" };
        if (d.Length > 1 && d[0] == 0xFF && (d[1] & 0xE0) == 0xE0) return new[] { ".mp3" };

        // SVG はテキストなので、先頭のほうに <svg があるかで見る
        var head = Encoding.UTF8.GetString(d, 0, Math.Min(d.Length, 1024)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (word == "画像" && head.StartsWith('<') && head.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return new[] { ".svg" };
        return null;
    }

    /// <summary>保存の既定名の拡張子を、中身の種類に合わせる（中身が分からなければ、そのまま）</summary>
    private static string MatchExtension(string name, byte[] data, string word)
    {
        var exts = SniffMediaExtensions(data, word);
        if (exts == null) return name;
        var current = Path.GetExtension(name);
        if (exts.Contains(current, StringComparer.OrdinalIgnoreCase)) return name;
        // 別のメディアや実行できる種類の拡張子は置き換え、それ以外（名前の一部の「.」など）は後ろに足す
        bool replace = DownloadWindow.IsRisky(name) || current.ToLowerInvariant() is
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" or ".avif" or ".ico" or
            ".mp4" or ".webm" or ".mov" or ".mp3" or ".m4a" or ".wav" or ".ogg" or ".flac" or ".aac" or
            ".php" or ".asp" or ".aspx" or ".jsp" or ".cgi";
        return (replace ? Path.GetFileNameWithoutExtension(name) : name) + exts[0];
    }

    /// <summary>
    /// 取得した中身を書き出し、「インターネットから入手」の印（Zone.Identifier）を付ける。印を付けられたら true。
    /// 印の無い状態のファイルが保存先に現れないように、一時ファイルに印を付けてから置き換える
    /// </summary>
    private bool WriteDownloadedMedia(string path, byte[] data, string url)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            File.WriteAllBytes(tmp, data);
            bool marked = false;
            try
            {
                // Stealth では、どこから取ったかをファイルに残さない（data: は長いので書かない）
                var host = !IsStealth && Uri.TryCreate(url, UriKind.Absolute, out var u) && IsHttp(u)
                    ? "HostUrl=" + u.AbsoluteUri + "\r\n" : "";
                File.WriteAllText(tmp + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n" + host);
                marked = true;
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.Motw", ex); }   // NTFS 以外のドライブには付けられない
            File.Move(tmp, path, overwrite: true);
            return marked;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception ex) { Program.LogIgnored("MainWindow.MediaMenu.TempDelete", ex); }
        }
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
        name = MatchExtension(name, bytes, word);
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = "すべてのファイル|*.*", Title = "名前を付けて" + word + "を保存" };
        if (dlg.ShowDialog(this) != true) { StatusText.Text = ""; return; }
        // 名前は画面で自由に変えられるので、決まった名前で確かめる
        var path = dlg.FileName;
        if (DownloadWindow.IsRisky(path) &&
            !RetroMessage.Show(this, $"「{Path.GetFileName(path)}」は、開くとプログラムとして実行されるおそれのある種類のファイルです。\n\nこの名前で保存しますか？", word + "を保存", true, true))
        {
            StatusText.Text = "保存を中止しました";
            return;
        }
        try
        {
            bool marked = await Task.Run(() => WriteDownloadedMedia(path, bytes, url));
            StatusText.Text = word + (marked ? "を保存しました" : "を保存しました（このドライブには「インターネットから入手」の印を付けられません）");
        }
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
