using System.IO;
using System.Text.Json;
using System.Windows;

namespace NetCompass;

/// <summary>表示中のページから、画像・動画・添付ファイルを抽出する</summary>
public partial class MainWindow
{
    private const string MediaScript = """
    (() => {
      const out = [], seen = new Map(); let frames = 0, blobs = 0;
      const exts = /\.(png|jpe?g|gif|webp|avif|bmp|ico|svg|mp4|webm|mov|m4v|mkv|mp3|m4a|wav|ogg|flac|pdf|zip|7z|rar|lzh|gz|exe|msi|docx?|xlsx?|pptx?|csv|txt|epub)$/i;
      const add = (raw, kind, base, w, h) => {
        if (!raw || out.length >= 2000) return;
        let u; try { u = new URL(raw, base); } catch { return; }
        if (u.protocol === 'blob:' || /\.(m3u8|mpd)$/i.test(u.pathname)) { blobs++; return; }
        if (!/^(https?|data):$/.test(u.protocol) || (u.protocol === 'data:' && (u.href.length > 4e6 || !/^data:(image|video|audio)\//.test(u.href)))) return;
        u.hash = '';
        const old = seen.get(u.href);
        if (old) { if (!old.w && w) { old.w = w; old.h = h; } return; }
        const item = { u: u.href, k: kind, w: w || 0, h: h || 0 };
        seen.set(u.href, item); out.push(item);
      };
      const walk = (root, doc) => {
        const base = doc.baseURI;
        for (const el of root.querySelectorAll('*')) {
          const t = el.localName;
          if (t === 'img') {
            add(el.currentSrc || el.src, '画像', base, el.naturalWidth, el.naturalHeight);
            add(el.getAttribute('data-src') || el.getAttribute('data-original'), '画像', base);
          }
          if (t === 'img' || (t === 'source' && el.parentElement?.localName === 'picture'))
            for (const m of (el.getAttribute('srcset') || '').matchAll(/(\S+?)(?:\s+[\d.]+[wx])?\s*(?:,\s+|,$|$)/g)) add(m[1], '画像', base);
          if (t === 'video') { add(el.currentSrc || el.getAttribute('src'), '動画', base, el.videoWidth, el.videoHeight); add(el.getAttribute('poster'), '画像', base); }
          if (t === 'audio') add(el.currentSrc || el.getAttribute('src'), '音声', base);
          if (t === 'source' && /^(video|audio)$/.test(el.parentElement?.localName)) add(el.getAttribute('src'), el.parentElement.localName === 'video' ? '動画' : '音声', base);
          if (t === 'image') add(el.getAttribute('href') || el.getAttribute('xlink:href'), '画像', base);
          if (t === 'embed') add(el.getAttribute('src'), 'ファイル', base);
          if (t === 'object') add(el.getAttribute('data'), 'ファイル', base);
          if (t === 'a' && el.href && typeof el.href === 'string') {
            let path = ''; try { path = new URL(el.href).pathname; } catch {}
            const x = (path.match(exts) || [])[1]?.toLowerCase();
            if (x || el.hasAttribute('download'))
              add(el.href, /^(png|jpe?g|gif|webp|avif|bmp|ico|svg)$/.test(x) ? '画像' : /^(mp4|webm|mov|m4v|mkv)$/.test(x) ? '動画' : /^(mp3|m4a|wav|ogg|flac)$/.test(x) ? '音声' : 'ファイル', base);
          }
          for (const p of [null, '::before', '::after']) {
            const bg = doc.defaultView.getComputedStyle(el, p).backgroundImage;
            if (bg && bg !== 'none') for (const m of bg.matchAll(/url\("((?:[^"\\]|\\.)*)"\)/g)) add(m[1].replace(/\\(.)/g, '$1'), '画像', base);
          }
          if (el.shadowRoot) walk(el.shadowRoot, doc);
          if (t === 'iframe' || t === 'frame') { if (el.contentDocument) walk(el.contentDocument, el.contentDocument); else frames++; }
        }
      };
      walk(document, document);
      return { items: out, frames, blobs };
    })()
    """;

    private void Media_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var tab = _current;
        if (tab == null || tab.ShowingPortal || tab.IsSleeping || tab.WebView.CoreWebView2 is not { } core)
        {
            StatusText.Text = "このページからはメディアを抽出できません";
            return;
        }
        try
        {
            StatusText.Text = "メディアを抽出しています...";
            using var doc = JsonDocument.Parse(await core.ExecuteScriptAsync(MediaScript));
            var root = doc.RootElement;
            var list = root.GetProperty("items").EnumerateArray().Select(ToEntry).ToList();
            int frames = root.GetProperty("frames").GetInt32(), blobs = root.GetProperty("blobs").GetInt32();
            string note = (frames > 0 ? $" 別サイトの枠 {frames} 件の中身は対象外です。" : "")
                        + (blobs > 0 ? $" ストリーミング形式など {blobs} 件は取得できません。" : "");
            if (list.Count == 0) { StatusText.Text = "保存できるメディアは見つかりませんでした。" + note; return; }
            var source = new MediaSource { Core = core, Page = core.PageUrl(), UserAgent = core.Settings.UserAgent };
            StatusText.Text = "";
            new MediaWindow(list, source, IsStealth, note) { Owner = this }.Show();   // 保存の進み具合も操作できるよう、モーダルにしない
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.Media", ex);
            StatusText.Text = "メディアを抽出できませんでした";
        }
    }, "MainWindow.Media");

    /// <summary>
    /// data: URL（data:[種類][;パラメータ][;base64],中身）の「種類」から、保存するときの拡張子を決める（image/jpeg → jpg、image/svg+xml → svg）。
    /// 種類が無い・拡張子として使えない形（長い・英数字以外を含む）のときは bin。中身の文字を拡張子にしてしまわないよう、種類の部分だけを見る
    /// </summary>
    private static string DataUrlExt(string url)
    {
        int end = url.IndexOfAny(new[] { ';', ',' });
        var mime = end > 5 ? url.Substring(5, end - 5).Trim().ToLowerInvariant() : "";
        int slash = mime.IndexOf('/');
        var sub = slash >= 0 ? mime[(slash + 1)..] : "";
        int plus = sub.IndexOf('+');
        if (plus >= 0) sub = sub[..plus];   // svg+xml → svg
        if (sub == "jpeg") sub = "jpg";
        else if (sub is "x-icon" or "vnd.microsoft.icon") sub = "ico";
        else if (sub == "plain") sub = "txt";
        return sub.Length is > 0 and <= 8 && sub.All(char.IsAsciiLetterOrDigit) ? sub : "bin";
    }

    private static MediaEntry ToEntry(JsonElement j, int index)
    {
        string url = j.GetProperty("u").GetString() ?? "", name = "", ext = "";
        if (url.StartsWith("data:", StringComparison.Ordinal))
        {
            ext = DataUrlExt(url);
            name = $"data_{index + 1}.{ext}";
        }
        else if (Uri.TryCreate(url, UriKind.Absolute, out var u))
        {
            name = Uri.UnescapeDataString(u.Segments[^1].TrimEnd('/'));
            name = FileNames.Clean(name, "");
            ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
            if (name.Length > 120) name = name[..(110)] + (ext.Length is > 0 and < 9 ? "." + ext : "");
        }
        if (name.Length == 0) name = $"media_{index + 1}";
        name = FileNames.AvoidReserved(name);   // Windows の予約名は避ける
        return new MediaEntry
        {
            Url = url, Name = name, Ext = ext, Kind = j.GetProperty("k").GetString() ?? "ファイル",
            W = j.GetProperty("w").GetInt32(), H = j.GetProperty("h").GetInt32(),
        };
    }
}
