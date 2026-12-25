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
    // ───────── MiniView（ピクチャーインピクチャー形式の小さなウィンドウ） ─────────

    /// <summary>触った順のウィンドウ（最後が一番新しい）</summary>
    private static readonly List<MainWindow> _activationOrder = new();

    /// <summary>MiniView のタブを戻す先：いまアクティブなウィンドウ、無ければ最後に触ったウィンドウ（Stealth のタブは Stealth のウィンドウへ）。
    /// どちらも無ければ、空のウィンドウを新しく開く</summary>
    public static MainWindow ReturnTarget(bool stealth)
    {
        var all = _activationOrder.Where(w => w.IsStealth == stealth && w.IsLoaded).ToList();
        var real = all.Where(x => !x.IsHiddenHost).ToList();   // 画面に出ない入れ物のウィンドウは、ふつうのウィンドウが無いときだけ使う
        var w = real.FirstOrDefault(x => x.IsActive) ?? real.LastOrDefault() ?? all.LastOrDefault();
        if (w != null) return w;
        var nw = new MainWindow(stealth, null, empty: true);
        nw.Show();
        return nw;
    }

    private void TabMiniView_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab != null) OpenMiniView(tab);
    }

    /// <summary>タブを MiniView にする（タブの右クリック・ページの右クリックから）</summary>
    private void OpenMiniView(BrowserTab tab, string? watchId = null, bool videoOnly = false)
    {
        if (!_tabs.Contains(tab)) return;
        if (tab.IsPinned) { StatusText.Text = "ピン留めされたタブは MiniView で表示できません"; return; }
        if (tab.IsSleeping || tab.Initializing || tab.WebView.CoreWebView2 == null)
        {
            StatusText.Text = "休止中・準備中のタブは MiniView で表示できません";
            return;
        }
        var from = ScreenRectDip(ContentHost) ?? new Rect(Left, Top, ActualWidth, ActualHeight);
        if (IsHiddenHost)
        {
            // 画面の外にあるウィンドウから飛んでこないよう、右下の隅から広がるようにする
            var work = SystemParameters.WorkArea;
            from = new Rect(work.Right - 80, work.Bottom - 50, 80, 50);
        }
        DetachTab(tab);
        MiniViewWindow.Open(tab, from, this, watchId, videoOnly);
    }

    /// <summary>ツール → MiniViewで再生（Ctrl+Shift+Y・クイックコマンドからも）：いま見ているタブの動画だけを MiniView に出す</summary>
    private void MiniViewVideo_Click(object s, RoutedEventArgs e)
    {
        if (_current == null) { StatusText.Text = "MiniView で再生できるタブがありません"; return; }
        OpenMiniViewVideo(_current);
    }

    private void TabMiniViewVideo_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab != null) OpenMiniViewVideo(tab);
    }

    /// <summary>「MiniViewで再生」：タブの動画プレーヤーだけを MiniView に出す（ページ全体ではなく、再生中の動画だけ）。
    /// タブごと MiniView に移るので、再生位置は途切れない。「元に戻す」で、ふつうのタブとして戻る</summary>
    internal void OpenMiniViewVideo(BrowserTab tab) => AsyncHandler.Run(async () =>
    {
        try
        {
            if (!_tabs.Contains(tab)) return;
            var core = tab.WebView.CoreWebView2;
            if (tab.IsPinned || tab.IsSleeping || tab.Initializing || core == null) { OpenMiniView(tab); return; }   // 出せない理由は OpenMiniView が知らせる
            string r = await core.ExecuteScriptAsync(VideoOnlyScript.Detect);
            if (!_tabs.Contains(tab)) return;   // 待っている間にタブが閉じられた・移された
            if (!r.Contains("yes")) { StatusText.Text = "このページに再生できる動画が見つかりません"; return; }
            OpenMiniView(tab, null, videoOnly: true);
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MiniView.OpenMiniViewVideo", ex); }
    }, "MainWindow.OpenMiniViewVideo");

    /// <summary>リンクを、新しいタブを作って、そのまま MiniView にして開く（すでにある MiniView はそのままで、もうひとつ増える）</summary>
    internal void OpenLinkInMiniView(string url) => AsyncHandler.Run(async () =>
    {
        try
        {
            var before = _tabs.ToHashSet();
            await AddTabAsync(url);
            var tab = _tabs.FirstOrDefault(t => !before.Contains(t));
            if (tab == null) return;
            if (tab.WebView.CoreWebView2 == null) { StatusText.Text = "MiniView を開けませんでした"; return; }
            OpenMiniView(tab);
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.MiniView.OpenLinkInMiniView", ignoredEx1); }
    }, "MainWindow.OpenLinkInMiniView");

    /// <summary>タブを、閉じずに（WebView2 を破棄せずに）このウィンドウから外す</summary>
    private void DetachTab(BrowserTab tab, bool refill = true)
    {
        int index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (tab == _htmlFsTab) LeaveHtmlFullScreen();
        if (_hideTab == tab) _hideTab = null;
        if (InSplit(tab)) { _splitA = _splitB = null; ApplyLayout(); }
        tab.MiniViewReturn = (this, MakePlacement(tab, ""));
        _tabs.Remove(tab);
        ContentHost.Children.Remove(tab.WebView);
        tab.IsSelected = false;
        if (_tabs.Count == 0)
        {
            // 最後の1つのタブを MiniView にしても、NetCompass 本体は閉じない（空いたところに新しいタブを開く）
            _current = null;
            if (refill && !IsHiddenHost) _ = AddTabAsync(NewTabTarget);   // 画面に出ない入れ物のウィンドウは、空のままにする
            return;
        }
        if (tab == _current)
        {
            Select(PickNextVisibleTab(index));
            FocusPage(_current!);
        }
        else SaveSession();
    }

    /// <summary>MiniView から戻ってきたタブを、元の位置に戻して選ぶ（読み込み直さない）</summary>
    public void AdoptTab(BrowserTab tab)
    {
        var wv = tab.WebView;
        var core = wv.CoreWebView2;
        if (core != null && tab.HostWindow != this)
        {
            tab.HostWindow = this;
            WireCore(tab, core, wv);   // 元のウィンドウのイベント処理は、HostWindow が替わったので以後は動かない
        }
        tab.HostWindow = this;
        if (core != null && !string.IsNullOrWhiteSpace(core.DocumentTitle) && !tab.ShowingPortal) tab.Title = core.DocumentTitle;
        wv.Visibility = Visibility.Collapsed;
        if (!ContentHost.Children.Contains(wv)) ContentHost.Children.Add(wv);
        if (IsStealth) tab.Group = null;
        // 出したウィンドウへ戻るときは元の位置へ。別のウィンドウなら一番右へ
        var place = tab.MiniViewReturn is { } r && ReferenceEquals(r.Window, this) ? (ClosedTab)r.Place : null;
        tab.MiniViewReturn = null;
        if (place != null) InsertRestoredTab(tab, place); else _tabs.Add(tab);
        NormalizePinnedOrder();
        if (place == null && tab.Group is { } mg)
        {
            if (_tabs.Any(t => t != tab && t.Group == mg)) AddToGroup(tab, mg);
            else mg.Collapsed = false;
        }
        NormalizeGroupOrder();
        RefreshGroups();
        Select(tab);
        SyncWebStatusBar(tab);
        RefreshState();
        UpdateWindowTitle();
        UpdateZoomText();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        FocusPage(tab);
    }

    /// <summary>MiniView の「元に戻す」が AdoptTab の途中で失敗したときに使う：このウィンドウがタブを受け取っているか</summary>
    internal bool OwnsTab(BrowserTab tab) => _tabs.Contains(tab);

    /// <summary>AdoptTab がタブを一覧に入れる前に失敗したとき：受け取りかけた WebView2 を取り外す（MiniView が付け直す）</summary>
    internal void RollbackAdopt(BrowserTab tab)
    {
        try { ContentHost.Children.Remove(tab.WebView); }
        catch (Exception ignoredExRb) { Program.LogIgnored("MainWindow.MiniView.RollbackAdopt", ignoredExRb); }
    }

    /// <summary>MiniView のページから開かれた新しいウィンドウ・タブを、このウィンドウで受ける</summary>
    public void HandleNewWindowFromMini(BrowserTab from, CoreWebView2NewWindowRequestedEventArgs e) => OnNewWindowRequested(from, e);

    /// <summary>MiniView が戻ってくるときに飛んでいく先（タブが入る位置）</summary>
    public Rect MiniReturnRect(BrowserTab tab)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        UpdateLayout();
        // このウィンドウから出したタブは、元の位置へ飛ぶ（AdoptTab の入れ先と同じ計算）
        if (tab.MiniViewReturn is { } mr && ReferenceEquals(mr.Window, this))
        {
            int at = RestoreIndex((ClosedTab)mr.Place);
            Rect? TabRect(int i) => i >= 0 && i < _tabs.Count
                && TabList.ItemContainerGenerator.ContainerFromItem(_tabs[i]) is FrameworkElement fe ? ScreenRectDip(fe) : null;
            // 今その番号にいるタブの場所に入る。右に何も無ければ、左隣のすぐ右
            if (TabRect(at) is { } next) return new Rect(next.Left, next.Top, 160, Math.Max(next.Height, 24));
            if (TabRect(at - 1) is { } prev) return new Rect(prev.Right, prev.Top, 160, Math.Max(prev.Height, 24));
        }
        FrameworkElement? last = _tabs.Count > 0 ? TabList.ItemContainerGenerator.ContainerFromItem(_tabs[^1]) as FrameworkElement : null;
        var r = last != null ? ScreenRectDip(last) : null;
        if (r is { } lr) return new Rect(lr.Right, lr.Top, 160, Math.Max(lr.Height, 24));
        var t = ScreenRectDip(TabList);
        if (t is { } tr) return new Rect(tr.Left + 8, tr.Bottom - 24, 160, 24);
        return new Rect(Left + 20, Top + 40, 160, 24);
    }

    /// <summary>要素の画面上の範囲（WPF の座標単位）</summary>
    internal static Rect? ScreenRectDip(FrameworkElement fe)
    {
        try
        {
            var src = PresentationSource.FromVisual(fe);
            if (src?.CompositionTarget == null || fe.ActualWidth <= 0) return null;
            var m = src.CompositionTarget.TransformFromDevice;
            var a = m.Transform(fe.PointToScreen(new Point(0, 0)));
            var b = m.Transform(fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight)));
            return new Rect(a, b);
        }
        catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.MiniView.ScreenRectDip", ignoredEx2); return null; }
    }
}
