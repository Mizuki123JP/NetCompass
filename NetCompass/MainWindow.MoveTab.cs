using System.Windows;
using System.Windows.Threading;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── タブを新しいウィンドウに移動 ─────────

    private void TabMoveToNewWindow_Click(object s, RoutedEventArgs e)
    {
        if (TabFromMenu(s) is { } tab) MoveTabToNewWindow(tab);
    }

    /// <summary>いま移せないときは、その理由（移せるときは null）</summary>
    private string? MoveTabBlockReason(BrowserTab tab, bool toWindow = false)
    {
        // 別のウィンドウへ移すときは、最後の1つでも移せる（元のウィンドウは閉じる）
        if (!toWindow && _tabs.Count < 2) return "タブが1つだけのときは、移動できません";
        if (tab.IsSleeping || tab.Initializing || tab.WebView.CoreWebView2 == null)
            return "休止中・準備中のタブは移動できません（一度表示してから、もう一度お試しください）";
        return null;
    }

    /// <summary>タブを、読み込み直さずに新しいウィンドウへ移す（外し方と受け取り方は、MiniView と同じ）。
    /// Stealth のタブは Stealth のウィンドウへ。タブグループからは外れる</summary>
    private void MoveTabToNewWindow(BrowserTab tab, TabDropPoint? drop = null) => AsyncHandler.Run(async () =>
    {
        if (!_tabs.Contains(tab)) return;
        if (MoveTabBlockReason(tab) is { } reason) { StatusText.Text = reason; return; }
        var nw = new MainWindow(IsStealth, null, empty: true);
        if (drop != null)
        {
            // ドラッグして外で離したとき：大きさは元のウィンドウ（最大化中は元に戻した大きさ）に合わせる
            var size = WindowState == WindowState.Normal ? new Size(ActualWidth, ActualHeight) : RestoreBounds.Size;
            nw.WindowStartupLocation = WindowStartupLocation.Manual;
            nw.WindowState = WindowState.Normal;
            nw.Left = Left + 32;
            nw.Top = Top + 32;
            if (!size.IsEmpty) { nw.Width = size.Width; nw.Height = size.Height; }
        }
        else if (WindowState == WindowState.Normal)
        {
            // 元のウィンドウと重なって気づかないことがないように、少しずらして出す
            nw.WindowStartupLocation = WindowStartupLocation.Manual;
            nw.WindowState = WindowState.Normal;
            nw.Left = Left + 32;
            nw.Top = Top + 32;
            nw.Width = ActualWidth;
            nw.Height = ActualHeight;
        }
        nw.Show();
        await nw.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);   // 新しいウィンドウの配置を待つ
        if (!nw.IsLoaded) return;
        if (drop is { } at) nw.MoveToDropPoint(at);
        if (!_tabs.Contains(tab) || MoveTabBlockReason(tab) != null) { nw.Close(); return; }   // 待っている間に状況が変わった
        try
        {
            DetachTab(tab);
            tab.Group = null;   // グループは、ウィンドウごとのもの
            tab.IsMultiSelected = false;
            RefreshGroups();
            nw.AdoptTab(tab);
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.MoveTabToNewWindow", ex);
            if (!nw.OwnsTab(tab))
            {
                // 受け取れなかった：タブを失わないように、元のウィンドウへ戻す
                nw.RollbackAdopt(tab);
                if (!_tabs.Contains(tab)) AdoptTab(tab);
                nw.Close();
                StatusText.Text = "タブを移動できませんでした";
                return;
            }
        }
        nw.SaveSession();
    }, "MainWindow.MoveTabToNewWindow");
}
