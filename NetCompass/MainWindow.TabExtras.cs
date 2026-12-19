using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────────── タブにマウスを合わせたときの表示（タイトル全文・メモリ使用量） ─────────────

    private void TabToolTip_Opened(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        if (s is not ToolTip tt || tt.PlacementTarget is not FrameworkElement { DataContext: BrowserTab tab }) return;
        string title = !string.IsNullOrWhiteSpace(tab.Title) ? tab.Title : (TabUrl(tab) ?? "");
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Text = title + "\nメモリ使用量: 計測中…" };
        tt.Content = tb;
        try { tb.Text = title + "\nメモリ使用量: " + await TabMemoryTextAsync(tab); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.TabToolTip_Opened", ex); tb.Text = title + "\nメモリ使用量: 取得できません"; }
    }, "MainWindow.TabToolTip_Opened");

    /// <summary>そのタブのページを動かしているプロセス（レンダラー）の使用メモリ。タスク マネージャーと同じく、ページのアドレスで探す</summary>
    private static async Task<string> TabMemoryTextAsync(BrowserTab tab)
    {
        if (tab.IsSleeping) return "休止中（メモリを手放しています）";
        var core = tab.WebView.CoreWebView2;
        if (core == null) return "準備中";
        string src = core.PageUrl();
        var infos = await core.Environment.GetProcessExtendedInfosAsync();
        double bytes = 0;
        bool found = false;
        foreach (var x in infos)
        {
            if (x.ProcessInfo.Kind != CoreWebView2ProcessKind.Renderer) continue;
            if (!x.AssociatedFrameInfos.Any(f => f.Source == src)) continue;
            try
            {
                using var p = Process.GetProcessById(x.ProcessInfo.ProcessId);
                bytes += p.WorkingSet64;
                found = true;
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.TabMemoryTextAsync", ex); /* 終了済み・アクセス不可 */ }
        }
        return found ? $"{bytes / 1048576.0:N0} MB" : "不明";
    }

    // ───────────── ファイルなどをドラッグしてタブの上で止めたら、そのタブへ移る ─────────────
    // （ページにドロップしてアップロードするとき、先に別のタブへ移っておけるように）

    private readonly DispatcherTimer _dragHoverTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private BrowserTab? _dragHoverTab;
    private DateTime _dragHoverSeen;
    private bool _dragHoverWired;

    private BrowserTab? TabUnder(DependencyObject? d)
    {
        BrowserTab? found = null;
        while (d != null)
        {
            if (ReferenceEquals(d, TabList)) return found;
            if (found == null && d is FrameworkElement { DataContext: BrowserTab t }) found = t;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    /// <summary>外から持ってきたもの（ファイルなど）が、選んでいないタブの上にあるとき、少し待ってからそのタブへ移る</summary>
    private void DragHoverSwitch(DragEventArgs e)
    {
        if (!_dragHoverWired) { _dragHoverTimer.Tick += DragHoverTimer_Tick; _dragHoverWired = true; }
        var tab = TabUnder(e.OriginalSource as DependencyObject);
        if (tab == null || tab == _current || !_tabs.Contains(tab)) { StopDragHover(); return; }
        _dragHoverSeen = DateTime.UtcNow;
        if (tab == _dragHoverTab && _dragHoverTimer.IsEnabled) return;
        _dragHoverTab = tab;
        _dragHoverTimer.Stop();
        _dragHoverTimer.Start();
    }

    private void DragHoverTimer_Tick(object? s, EventArgs e)
    {
        var tab = _dragHoverTab;
        // ドラッグ中は DragOver が続けて届く。途絶えていたら、タブの上から出た（またはドロップした）ということ
        bool still = (DateTime.UtcNow - _dragHoverSeen).TotalMilliseconds < 400;
        StopDragHover();
        if (still && tab != null && tab != _current && _tabs.Contains(tab)) Select(tab);
    }

    private void StopDragHover()
    {
        _dragHoverTimer.Stop();
        _dragHoverTab = null;
    }
}
