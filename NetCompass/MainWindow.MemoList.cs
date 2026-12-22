using System.Windows;

namespace NetCompass;

// ツール → メモの一覧。画面本体は MemoListWindow。ここは「開く」「削除を開いているページへ反映する」の受け持ち
public partial class MainWindow
{
    private static MemoListWindow? _memoList;

    private void MemoList_Click(object s, RoutedEventArgs e)
    {
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウではメモを使えません"; return; }
        if (_memoList != null)
        {
            if (_memoList.WindowState == WindowState.Minimized) _memoList.WindowState = WindowState.Normal;
            _memoList.Activate();
            return;
        }
        _memoList = new MemoListWindow(OpenMemoPage, RemoveMemosEverywhere) { Owner = this };
        _memoList.Closed += (_, _) => _memoList = null;
        _memoList.Show();
    }

    /// <summary>メモのあるページを開く。すでにそのページが開いているタブがあれば、そのタブへ移動する</summary>
    private void OpenMemoPage(string url)
    {
        foreach (var t in _tabs.ToList())
        {
            try
            {
                var core = t.WebView.CoreWebView2;
                if (core != null && MemoKeyFor(t, core) == url)
                {
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Select(t);
                    Activate();
                    return;
                }
            }
            catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.MemoList.OpenMemoPage", ignoredEx1); }
        }
        _ = AddTabAsync(url);
    }

    /// <summary>一覧から削除したメモを、開いているすべてのウィンドウのページの表示からも消す</summary>
    private static void RemoveMemosEverywhere(List<(string Key, string Id)> items)
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList())
            w.RemoveMemosFromPages(items);
    }

    private void RemoveMemosFromPages(List<(string Key, string Id)> items)
    {
        foreach (var t in _tabs.ToList())
        {
            try
            {
                var core = t.WebView.CoreWebView2;
                if (core == null) continue;
                var key = MemoKeyFor(t, core);
                if (key == null) continue;
                foreach (var it in items)
                    if (it.Key == key) _ = IsoWorld.EvalAsync(core, MemoScript.Command(it.Id, "del"));
            }
            catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.MemoList.RemoveMemosFromPages", ignoredEx2); }
        }
    }
}
