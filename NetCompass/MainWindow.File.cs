using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── ファイル メニュー（昔ながらの機能） ─────────

    private void OpenFile_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Webページ・画像・PDF|*.htm;*.html;*.xhtml;*.pdf;*.png;*.jpg;*.jpeg;*.gif;*.svg;*.txt|すべてのファイル (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == true) NavigateTo(new Uri(dlg.FileName).AbsoluteUri);
    }

    /// <summary>ページのタイトルから、保存ダイアログの既定のファイル名を作る（使えない文字を除き、60文字までにし、末尾の空白とピリオドを除く）</summary>
    private static string SafeFileName(string? title)
    {
        var n = FileNames.Clean(title, "");
        if (n.Length > 60) n = FileNames.Clean(n[..60], "");   // 切ったあとの末尾も整える
        return n;
    }

    private static readonly System.Text.RegularExpressions.Regex MetaCharsetRe = new(
        @"<meta\b[^>]*\bcharset\s*=[^>]*>|<meta\b[^>]*\bhttp-equiv\s*=\s*[""']?content-type[""']?[^>]*>",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(2));
    private static readonly System.Text.RegularExpressions.Regex HeadOpenRe = new(
        @"<head\b[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(2));

    /// <summary>
    /// 保存する HTML の文字コード指定を UTF-8 にそろえる（<head> の中の charset 指定・Content-Type の指定を除き、先頭に UTF-8 の指定を入れる）。
    /// 本文の中の文字列は触らない
    /// </summary>
    internal static string ForceUtf8Charset(string html)
    {
        const string meta = "<meta charset=\"utf-8\">";
        try
        {
            int headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            string head = headEnd >= 0 ? html[..headEnd] : html;
            string rest = headEnd >= 0 ? html[headEnd..] : "";
            head = MetaCharsetRe.Replace(head, "");
            var m = HeadOpenRe.Match(head);
            head = m.Success ? head.Insert(m.Index + m.Length, meta) : meta + head;
            return head + rest;
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException ex)
        {
            Program.LogIgnored("MainWindow.ForceUtf8Charset", ex);
            return meta + html;   // 時間切れのときは、先頭に指定を足すだけ（あとの指定は、先に書いたものが優先される）
        }
    }

    private void SaveHtml_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        var name = SafeFileName(_current!.Title);
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "ページを保存",
            Filter = "Web ページ、単一ファイル／画像なども含む (*.mhtml)|*.mhtml"
                   + "|Web ページ、HTML のみ (*.html)|*.html"
                   + "|テキスト ファイル (*.txt)|*.txt"
                   + "|PDF ファイル (*.pdf)|*.pdf",
            FileName = string.IsNullOrWhiteSpace(name) ? "page" : name,
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            // どの形式も一時ファイルに書いてから置き換える（ディスク不足などで失敗しても、同じ名前の既存ファイルを壊さない）
            switch (dlg.FilterIndex)
            {
                case 1:
                {
                    // ページの見た目に必要な画像・スタイルシートまで 1 つのファイルにまとめる
                    var r = await core.CallDevToolsProtocolMethodAsync("Page.captureSnapshot", "{\"format\":\"mhtml\"}");
                    using var doc = JsonDocument.Parse(r);
                    var data = doc.RootElement.GetProperty("data").GetString() ?? "";
                    await Task.Run(() => JsonFile.WriteAtomic(dlg.FileName, data));
                    StatusText.Text = "ページを保存しました（画像なども含む単一ファイル）";
                    break;
                }
                case 2:
                {
                    var json = await core.ExecuteScriptAsync("document.documentElement.outerHTML").WaitAsync(TimeSpan.FromSeconds(30));
                    var html = JsonSerializer.Deserialize<string>(json) ?? "";
                    // UTF-8 で書くので、ページ側の文字コード指定（Shift_JIS など）が残っていると、開き直したときに文字化けする。UTF-8 に差し替える
                    var page = "<!DOCTYPE html>\n" + ForceUtf8Charset(html);
                    await Task.Run(() => JsonFile.WriteAtomic(dlg.FileName, page));
                    StatusText.Text = "HTMLとして保存しました（画像などは含まれません）";
                    break;
                }
                case 3:
                {
                    var json = await core.ExecuteScriptAsync("document.body ? document.body.innerText : ''").WaitAsync(TimeSpan.FromSeconds(30));
                    var text = JsonSerializer.Deserialize<string>(json) ?? "";
                    await Task.Run(() => JsonFile.WriteAtomic(dlg.FileName, text));
                    StatusText.Text = "テキストとして保存しました";
                    break;
                }
                default:
                    await JsonFile.WriteAtomicAsync(dlg.FileName, tmp => core.PrintToPdfAsync(tmp));
                    StatusText.Text = "PDFとして保存しました";
                    break;
            }
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "保存に失敗しました。\n" + ex.Message, "ページを保存");
        }
    }, "MainWindow.SaveHtml_Click");

    private void PrintPreview_Click(object s, RoutedEventArgs e) => Print_Click(s, e);   // 独自の印刷プレビュー画面（設定とプレビューを1つの画面に表示）

    /// <summary>mailto の本文用のエンコード。英数字と、本文の中で意味を持たない記号（- . _ ~ : / ? = @ ; , ! * ' ( ) $）はそのまま、ほかは UTF-8 の %XX にする（& # % + なども %XX）</summary>
    private static string EscapeMailBody(string s)
    {
        const string Keep = "-._~:/?=@;,!*'()$";
        var sb = new System.Text.StringBuilder(s.Length + 16);
        var run = new System.Text.StringBuilder();
        void Flush() { if (run.Length > 0) { sb.Append(Uri.EscapeDataString(run.ToString())); run.Clear(); } }
        foreach (var c in s)
        {
            if (c < 128 && (char.IsAsciiLetterOrDigit(c) || Keep.Contains(c))) { Flush(); sb.Append(c); }
            else run.Append(c);
        }
        Flush();
        return sb.ToString();
    }

    private void SendMail_Click(object s, RoutedEventArgs e)
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        try
        {
            // mailto は標準どおり UTF-8 でパーセントエンコードして渡す（新しい Outlook は UTF-8 で読む）
            // 日本語は1文字が9文字に膨らむので、長いと ShellExecute の長さの上限（約2000文字）を超えて失敗する。
            // 超えるときは、URL（本文）は残して、タイトルを短くする
            // 本文の URL は、「/ : ? =」などメールの本文に入れても意味が変わらない文字を、そのまま残して短くする
            // （全部を %XX にすると、長いURLが上限を超えやすい）。それでも入りきらないときは、URL をクリップボードに入れる
            const int MaxMailtoLength = 1900;
            var body = "&body=" + EscapeMailBody(core.PageUrl());
            bool urlTooLong = false, copyFailed = false;
            var title = _current!.Title ?? "";
            var uri = "mailto:?subject=" + Uri.EscapeDataString(title) + body;
            if (uri.Length > MaxMailtoLength)
            {
                // 切ったあとの題名（サロゲートペアの途中では切らない。途中だと EscapeDataString が例外になる）
                string Cut(int n) => n > 0 && char.IsHighSurrogate(title[n - 1]) ? title[..(n - 1)] : title[..n];
                int len = title.Length;
                while (len > 0 && ("mailto:?subject=" + Uri.EscapeDataString(Cut(len) + "…") + body).Length > MaxMailtoLength)
                    len = Math.Max(0, len - Math.Max(1, len / 10));
                uri = "mailto:?subject=" + (len > 0 ? Uri.EscapeDataString(Cut(len) + "…") : "") + body;
                if (uri.Length > MaxMailtoLength)
                {
                    // URL だけで上限を超える。URL を途中で切ると別のページになってしまうので、本文には入れず、題名だけで開いて URL をコピーする
                    urlTooLong = true;
                    len = title.Length;
                    while (len > 0 && ("mailto:?subject=" + Uri.EscapeDataString(Cut(len) + "…")).Length > MaxMailtoLength)
                        len = Math.Max(0, len - Math.Max(1, len / 10));
                    uri = "mailto:?subject=" + (len > 0 ? Uri.EscapeDataString(Cut(len) + "…") : "");
                    try { Clipboard.SetText(core.PageUrl()); } catch (Exception ex) { Program.LogIgnored("MainWindow.SendMail.Clipboard", ex); urlTooLong = false; copyFailed = true; }
                }
            }
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            if (urlTooLong)
                RetroMessage.Show(this, "ページのアドレスが長く、メールの本文に入れられませんでした。\nアドレスはクリップボードにコピーしてあるので、メールの本文に貼り付けてください。", "ページをメールで送信");
            else if (copyFailed)
                RetroMessage.Show(this, "ページのアドレスが長く、メールの本文に入れられませんでした。\nクリップボードにもコピーできなかったので、アドレスバーからアドレスをコピーして、メールの本文に貼り付けてください。", "ページをメールで送信");
        }
        catch
        {
            RetroMessage.Show(this, "メールソフトを起動できませんでした。", "ページをメールで送信");
        }
    }

    private void PageProps_Click(object s, RoutedEventArgs e)
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        PageInfoWindow.Show(this, _current!, core);
    }

    private void Downloads_Click(object s, RoutedEventArgs e) => DownloadWindow.ShowWindow(this);

    /// <summary>ダウンロード一覧の「もう一度ダウンロード」：裏のタブで同じアドレスを開き直す</summary>
    internal static bool Redownload(DownloadItem item)
    {
        // Stealth の項目は Stealth ウィンドウで、通常の項目は通常のウィンドウで開く
        var wins = Application.Current.Windows.OfType<MainWindow>()
            .Where(w => w.IsLoaded && !w.IsHiddenHost && w.IsStealth == item.IsStealth).ToList();
        var win = wins.FirstOrDefault(w => item.StartedFrom is BrowserTab t && w._tabs.Contains(t)) ?? wins.FirstOrDefault();
        if (win == null) return false;
        AsyncHandler.Run(async () => await win.AddTabAsync(item.SourceUri, background: true, closeAfterDownload: true), "MainWindow.Redownload");
        return true;
    }

    private void Shortcuts_Click(object s, RoutedEventArgs e)
        => ShortcutsWindow.Show(this, CustomShortcutsText() +
            "Ctrl+T  新しいタブ\nCtrl+W  タブを閉じる\nCtrl+Shift+T  閉じたタブを開き直す\n" +
            "Ctrl+Tab / Ctrl+Shift+Tab  タブの切り替え\nCtrl+1〜8  n番目のタブ / Ctrl+9  最後のタブ\nCtrl+Shift+A  開いているタブを検索\nCtrl+Shift+P  クイックコマンド（メニューの機能を名前で検索して実行）\n" +
            "Ctrl+N  新しいウィンドウ\nCtrl+Shift+N  新しい Stealth ウィンドウ\nCtrl+O  ファイルを開く\nCtrl+Shift+S  ページ全体のスクリーンショット\nCtrl+L / F6  アドレスバー\nCtrl+E  検索ボックス\n" +
            "Ctrl+F  ページ内検索\nCtrl+D  お気に入りに追加\nCtrl+Shift+D  あとで読む（リストに追加）\nCtrl+Shift+L  あとで読むリスト\nAlt+H  選択した文字をハイライト（最後に使った色。もう一度押すと解除）\nCtrl+Shift+B  スクラップブック（ハイライト・メモ・あとで読む をページごとに一覧）\nCtrl+H  履歴\nCtrl+J  ダウンロード\nCtrl+,  環境設定\n" +
            "Alt+K  マウスの位置にアンカーを打つ（もう一度押すと消す）    Alt+M  マウスの位置にメモを追加    Delete  マウスを乗せたメモを削除    Ctrl+Shift+M  メモの一覧\nCtrl+Shift+H  選択して要素を非表示\nCtrl+Shift+W  ページの一部をウォッチ    Ctrl+Shift+O  ウォッチの一覧\nCtrl+M  タブをミュート（もう一度で解除）\nCtrl+Shift+Y  MiniViewで再生（MiniView の中では 動画のみ ⇄ ページ全体 の切り替え）\nShift+Esc  タスクマネージャー    Ctrl+Shift+Delete  閲覧データの削除\n" +
            "Alt+←/→  戻る/進む    Alt+Home  ホーム\nF5 / Ctrl+R  更新    Esc  中止\n" +
            "Ctrl++ / Ctrl+- / Ctrl+0  拡大・縮小・100%\nF9  リーダーモード    F11  全画面    F12  開発者ツール\nEsc / F11  動画などの全画面を終える\n\n" +
                        // 【廃止】"MiniView（開いている間、どのアプリを使っていても有効）\nCtrl+Alt+T  クリック透過の切り替え\nCtrl+Alt+PageUp / PageDown  不透明度を上げる / 下げる\n\n" +
            "タブを中クリックで閉じる、タブバーの空き部分をダブルクリックで新しいタブ。\nリンクやファイルを、ウィンドウ（ページ以外の部分）にドラッグ&ドロップすると新しいタブで開きます。",
            "ショートカット キー一覧");

    // ───────── ファイル / 編集 メニュー ─────────

    private void Exit_Click(object s, RoutedEventArgs e)
    {
        App.RequestExit();   // これが最後のウィンドウなら、通知領域に残らず終了する（「終了」を選んだので）
        Close();
    }
    private void Print_Click(object s, RoutedEventArgs e)
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        // 独自PDFビューワーは全ページを描いてから、cmd/print で ShowPrintDialog が呼ばれる
        if (PdfViewerHost.IsViewing(core)) { _ = core.ExecuteScriptAsync("ncPrint()"); return; }
        ShowPrintDialog(core);
    }

    private void ShowPrintDialog(Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        var dlg = new PrintWindow(core) { Owner = this };
        dlg.ShowDialog();
        if (dlg.WantPdf) SavePdf_Click(this, new RoutedEventArgs());
    }
    private void Cut_Click(object s, RoutedEventArgs e) => _ = _current?.WebView.CoreWebView2?.ExecuteScriptAsync("document.execCommand('cut')");
    private void Copy_Click(object s, RoutedEventArgs e) => _ = _current?.WebView.CoreWebView2?.ExecuteScriptAsync("document.execCommand('copy')");
    private void SelectAll_Click(object s, RoutedEventArgs e) => _ = _current?.WebView.CoreWebView2?.ExecuteScriptAsync("document.execCommand('selectAll')");

    private void SavePdf_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        var name = SafeFileName(_current!.Title);
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PDF ファイル (*.pdf)|*.pdf",
            FileName = string.IsNullOrWhiteSpace(name) ? "page.pdf" : name + ".pdf",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            await JsonFile.WriteAtomicAsync(dlg.FileName, tmp => core.PrintToPdfAsync(tmp));
            StatusText.Text = "PDFとして保存しました";
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "保存に失敗しました。\n" + ex.Message, "PDFとして保存");
        }
    }, "MainWindow.SavePdf_Click");

    // ───────── ページ全体のスクリーンショット ─────────

    private const int ShotMaxPixels = 16000;   // Chromium が1枚で撮れる大きさの目安（これを超える長さは切る）
    private bool _shooting;

    private void Screenshot_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null || _shooting) return;

        var name = SafeFileName(_current!.Title);
        if (name.Length == 0) name = "screenshot";
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG 画像 (*.png)|*.png",
            FileName = $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.png",
        };
        if (dlg.ShowDialog(this) != true) return;

        _shooting = true;
        StatusText.Text = "スクリーンショットを撮影しています...";
        try
        {
            var (png, truncated) = await CaptureFullPageAsync(core);
            await Task.Run(() => JsonFile.WriteAtomic(dlg.FileName, png));
            StatusText.Text = truncated
                ? "スクリーンショットを保存しました（ページが長いため、先頭の部分だけです）"
                : "スクリーンショットを保存しました";
        }
        catch (Exception ex)
        {
            StatusText.Text = "スクリーンショットの保存に失敗しました";
            RetroMessage.Show(this, "スクリーンショットを保存できませんでした。\n" + ex.Message, "スクリーンショット");
        }
        finally { _shooting = false; }
    }, "MainWindow.Screenshot_Click");

    /// <summary>ページ全体（スクロールしないと見えない部分も）を、1枚のPNGにする</summary>
    private async Task<(byte[] Png, bool Truncated)> CaptureFullPageAsync(CoreWebView2 core)
    {
        // ウィンドウが小さいと見切れるので、撮る間だけ表示領域を広げる（小さくはしない）
        bool overridden = false;
        try
        {
            using (var m = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}")))
            {
                var v = m.RootElement.GetProperty("cssLayoutViewport");
                var c = m.RootElement.GetProperty("cssContentSize");
                double vw = v.GetProperty("clientWidth").GetDouble(), vh = v.GetProperty("clientHeight").GetDouble();
                double cw = c.GetProperty("width").GetDouble();
                int width = (int)Math.Ceiling(Math.Max(1280, Math.Max(vw, Math.Min(cw, 4096))));
                int height = (int)Math.Ceiling(Math.Max(800, vh));
                await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride",
                    JsonSerializer.Serialize(new { width, height, deviceScaleFactor = 0, mobile = false }));
                overridden = true;
            }
            await Task.Delay(400);   // 配置し直しを待つ
            return await CaptureAtCurrentSizeAsync(core);
        }
        finally
        {
            if (overridden)
            {
                try { await core.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride", "{}"); }
                catch (Exception ex) { Program.LogIgnored("MainWindow.File.CaptureFullPageAsync", ex); }
            }
        }
    }

    private async Task<(byte[] Png, bool Truncated)> CaptureAtCurrentSizeAsync(CoreWebView2 core)
    {
        // 1) 下の方で遅れて読み込まれる画像のために、いちど下まで流してから元の位置に戻す
        await PrimeLazyContentAsync(core);

        // 2) ページ全体の大きさ（CSSピクセル）
        using var metrics = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}"));
        var root = metrics.RootElement;
        var size = root.TryGetProperty("cssContentSize", out var c) ? c : root.GetProperty("contentSize");
        double w = Math.Ceiling(size.GetProperty("width").GetDouble());
        double h = Math.Ceiling(size.GetProperty("height").GetDouble());
        if (w < 1 || h < 1) throw new InvalidOperationException("ページの大きさを取得できませんでした。");

        // 画面の拡大率（125% など）に合わせて、くっきり撮る。ただし大きすぎないように
        double scale = Math.Clamp(System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX, 1.0, 2.0);
        double maxCss = ShotMaxPixels / scale;
        w = Math.Min(w, maxCss);
        bool truncated = h > maxCss;
        h = Math.Min(h, maxCss);

        // 3) ビューポートの外まで含めて撮る
        string args = JsonSerializer.Serialize(new
        {
            format = "png",
            fromSurface = true,
            captureBeyondViewport = true,
            clip = new { x = 0, y = 0, width = w, height = h, scale },
        });
        using var shot = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", args));
        var data = shot.RootElement.GetProperty("data").GetString();
        if (string.IsNullOrEmpty(data)) throw new InvalidOperationException("画像を取得できませんでした。");
        return (Convert.FromBase64String(data), truncated);
    }

    private static async Task PrimeLazyContentAsync(CoreWebView2 core)
    {
        const string js = @"(async () => {
            const wait = ms => new Promise(r => setTimeout(r, ms));
            const to = (x, y) => window.scrollTo({ left: x, top: y, behavior: 'instant' });
            const se = document.scrollingElement || document.documentElement;
            const x0 = window.scrollX, y0 = window.scrollY;
            const step = Math.max(window.innerHeight * 0.8, 200);
            let y = 0, n = 0;
            while (n < 40 && y < se.scrollHeight) { to(0, y); await wait(100); y += step; n++; }
            to(0, se.scrollHeight); await wait(150);
            to(x0, y0); await wait(200);
            return true;
        })()";
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression = js, awaitPromise = true }));
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.File.PrimeLazyContentAsync", ignoredEx1); /* 流せなくても、そのまま撮る */ }
    }

    // ───────── お気に入りのインポート / エクスポート ─────────

    private void ImportFavorites_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "お気に入りのインポート",
            Filter = "ブックマーク HTML ファイル (*.html;*.htm)|*.html;*.htm|すべてのファイル (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var (items, folders) = BookmarkIO.Import(dlg.FileName);
            var (added, skipped) = App.Favorites.ImportMany(items, folders);
            RetroMessage.Show(this,
                $"{added} 件のお気に入りをインポートしました。" + (skipped > 0 ? $"\n（登録済みの {skipped} 件は除きました）" : ""),
                "お気に入りのインポート");
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "インポートに失敗しました。\n" + ex.Message, "お気に入りのインポート");
        }
    }

    private void ExportFavorites_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "お気に入りのエクスポート",
            Filter = "ブックマーク HTML ファイル (*.html)|*.html",
            FileName = "NetCompass-favorites",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            BookmarkIO.Export(dlg.FileName, App.Favorites.Snapshot(), App.Favorites.Folders);
            StatusText.Text = "お気に入りをエクスポートしました";
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "エクスポートに失敗しました。\n" + ex.Message, "お気に入りのエクスポート");
        }
    }
}
