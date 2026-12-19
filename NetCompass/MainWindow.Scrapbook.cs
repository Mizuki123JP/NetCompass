using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

// ツール → スクラップブック。画面本体は ScrapbookWindow。
// ここは「開く」「一覧から削除したハイライトを、開いているページの表示からも消す」「ページのタイトルを控える」の受け持ち。
// メモを開く・消す処理は、メモの一覧（MainWindow.MemoList.cs）と共通のものを使う
public partial class MainWindow
{
    private static ScrapbookWindow? _scrapbook;

    private void Scrapbook_Click(object s, RoutedEventArgs e)
    {
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウではスクラップブックを使えません"; return; }

        // 開いているページのタイトルを、いまのうちに控えておく（ハイライト・メモを付けたあと、読み込み直さずに開いても分かるように）
        RememberTitlesEverywhere();

        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        string? currentKey = tab != null && core != null ? MemoKeyFor(tab, core) : null;

        var win = _scrapbook;
        if (win == null)
        {
            win = new ScrapbookWindow(OpenMemoPage, RemoveMemosEverywhere, RemoveHighlightsEverywhere,
                msg => StatusText.Text = msg) { Owner = this };
            win.Closed += (_, _) => _scrapbook = null;
            _scrapbook = win;
            win.Show();
        }
        else
        {
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
        }
        // いま見ているページに書き込みがあれば、そのページを選んでおく
        if (currentKey != null) win.SelectPage(currentKey);
    }

    /// <summary>一覧から削除したハイライトを、開いているすべてのウィンドウのページの表示からも消す</summary>
    private static void RemoveHighlightsEverywhere(List<(string Key, string Id)> items)
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList())
            w.RemoveHighlightsFromPages(items);
    }

    private void RemoveHighlightsFromPages(List<(string Key, string Id)> items)
    {
        foreach (var t in _tabs.ToList())
        {
            try
            {
                var core = t.WebView.CoreWebView2;
                if (core == null) continue;
                var key = HighlightKeyFor(t, core);
                if (key == null) continue;
                foreach (var it in items)
                    if (it.Key == key) HighlightCommand(core, it.Id, "del");
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.Scrapbook.RemoveHighlightsFromPages", ex); }
        }
    }

    // ───────── ページのタイトルを控える（書き込みのあるページだけ。PageTitleStore） ─────────

    /// <summary>このページに書き込み（ハイライト・メモ）があれば、いまのタイトルを控える</summary>
    private void RememberPageTitle(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            if (IsStealth || tab.ShowingPortal) return;
            PageTitleStore.Remember(MemoStore.PageKey(core.PageUrl()), core.DocumentTitle);
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Scrapbook.RememberPageTitle", ex); }
    }

    private static void RememberTitlesEverywhere()
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList())
        {
            if (w.IsStealth) continue;
            foreach (var t in w._tabs.ToList())
            {
                try
                {
                    var core = t.WebView.CoreWebView2;
                    if (core != null) w.RememberPageTitle(t, core);
                }
                catch (Exception ex) { Program.LogIgnored("MainWindow.Scrapbook.RememberTitlesEverywhere", ex); }
            }
        }
    }
}
