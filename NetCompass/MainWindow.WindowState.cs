using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── ウィンドウの位置と大きさの記憶 ─────────

    private static bool _boundsLoaded;
    private WindowState _lastShownState = WindowState.Normal;   // 最小化されていないときの直近の状態

    /// <summary>
    /// 保存した位置・大きさを使う。ふつうは最初のウィンドウだけ（_boundsLoaded）。
    /// force=true は、画面の外に置いていた入れ物のウィンドウを表に出すとき用：フラグに関係なく、必ず画面の中へ移す
    /// （保存した値が使えないときは、画面の中央に出す）
    /// </summary>
    private void LoadWindowBounds(bool force = false)
    {
        if (_boundsLoaded && !force) return;
        _boundsLoaded = true;
        var d = App.Settings.Data;
        if (d.WindowWidth < 300 || d.WindowHeight < 200)
        {
            if (force) CenterOnWorkArea();
            return;
        }

        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        // 画面より大きくならないようにする（モニターの構成が変わったときのため）
        double w = Math.Min(d.WindowWidth, screen.Width);
        double h = Math.Min(d.WindowHeight, screen.Height);
        Width = w;
        Height = h;
        // タイトルバーが操作できるだけ画面に残っているときだけ、保存した位置を使う（幅100・高さ30以上）。
        // そうでなければ位置は使わない（画面の中央に出す）
        var bar = Rect.Intersect(screen, new Rect(d.WindowLeft, d.WindowTop, w, 40));
        if (!bar.IsEmpty && bar.Width >= Math.Min(100, w) && bar.Height >= 30)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            // 全体が画面の中に収まるように寄せる
            Left = Math.Max(screen.Left, Math.Min(d.WindowLeft, screen.Right - w));
            Top = Math.Max(screen.Top, Math.Min(d.WindowTop, screen.Bottom - h));
        }
        else if (force) CenterOnWorkArea();
        if (d.WindowMaximized) WindowState = WindowState.Maximized;
    }

    /// <summary>メインの画面の作業領域の中央に置く（大きさは、いまの値。作業領域より大きければ縮める）</summary>
    private void CenterOnWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        double w = double.IsNaN(Width) || Width <= 0 ? 1000 : Math.Min(Width, wa.Width);
        double h = double.IsNaN(Height) || Height <= 0 ? 700 : Math.Min(Height, wa.Height);
        Width = w;
        Height = h;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = wa.Left + (wa.Width - w) / 2;
        Top = wa.Top + (wa.Height - h) / 2;
    }

    private void SaveWindowBounds()
    {
        if (!IsOnlyWindow) return;
        bool full = WindowStyle == WindowStyle.None;
        var b = full ? _fsPrevBounds
              : WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (b.IsEmpty || b.Width < 300 || b.Height < 200) return;
        var d = App.Settings.Data;
        d.WindowLeft = b.Left;
        d.WindowTop = b.Top;
        d.WindowWidth = b.Width;
        d.WindowHeight = b.Height;
        var shown = WindowState == WindowState.Minimized ? _lastShownState : WindowState;
        d.WindowMaximized = full ? _fsPrevState == WindowState.Maximized : shown == WindowState.Maximized;
        App.Settings.Save();
    }

    // ───────── 全画面表示：マウスを上端に持っていくとバーが出る ─────────

    private readonly DispatcherTimer _fsTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Dictionary<FrameworkElement, Visibility> _fsSaved = new();
    private bool _fsBarsShown;
    private int _fsOutside;

    private IEnumerable<FrameworkElement> FsBars => new FrameworkElement[]
        { MenuBarBorder, ToolBarBorder, LinkBarBorder, TabBarGrid, StatusBarBorder };

    private void ApplyFullScreenUi()
    {
        _menuPeek = false;
        _menuPeekOpenedFsBars = false;
        StopMenuAnim();
        if (WindowStyle == WindowStyle.None)
        {
            _fsSaved.Clear();
            foreach (var b in FsBars) _fsSaved[b] = b.Visibility;
            SetFsBars(false);
            _fsTimer.Start();
        }
        else
        {
            _fsTimer.Stop();
            StopFsSlide();
            foreach (var b in FsBars) if (_fsSaved.TryGetValue(b, out var v)) b.Visibility = v;
            _fsBarsShown = false;
            _fsAnimUntil = 0;
            ApplyMenuBarVisibility();   // 全画面の間に変えた設定も反映する
        }
        foreach (var t in _tabs) SyncWebStatusBar(t);
        UpdateStatusBubble();
    }

    private const int FsSlideMs = 180;   // バーがスッと出入りするアニメーションの長さ（MiniView を戻すときと同じ、10ms ごとの時間ベース・だんだんゆっくり）
    private long _fsAnimUntil;           // このTickCountまでは出現アニメーション中（バーの位置が途中なので、隠す判定をしない）
    private DispatcherTimer? _fsSlideTimer;
    private List<FrameworkElement> _fsSlideBars = new();
    private double _fsSlideK;            // アニメーションの途中の位置（0 = 完全に隠れた、1 = 完全に出た）

    /// <summary>
    /// 全画面中のバーを出す・隠す。animate=true のときは、上からスッと下ろして出す／上へスッと引っ込める（マウスの動きに合わせたとき）。
    /// Ctrl+L などでバーを出すときと、ほかの理由で隠すときは、すぐに切り替える。
    /// 全画面中は、ステータスバー（画面下）は出さない（リンク先などは、WebView2 標準の左下の表示が出る）
    /// </summary>
    private void SetFsBars(bool show, bool animate = false)
    {
        // アニメーションの途中で向きが変わったら、その位置から続ける（ぱっと飛ばない）
        double from = _fsSlideTimer != null ? _fsSlideK : (show ? 0 : 1);
        _fsBarsShown = show;
        _fsOutside = 0;
        StopFsSlide();
        StopMenuAnim();
        if (!show) { _menuPeek = false; _menuPeekOpenedFsBars = false; }
        bool slide = animate && SystemParameters.ClientAreaAnimation;   // Windows の「アニメーションで表示する」がオフのときは、アニメーションしない
        foreach (var b in FsBars)
        {
            if (ReferenceEquals(b, StatusBarBorder)) { b.Visibility = Visibility.Collapsed; continue; }
            // メニューバーを隠す設定のときは、Alt で出したときだけ含める
            if (show && ReferenceEquals(b, MenuBarBorder)) b.Visibility = !MenuBarHidden || _menuPeek ? Visibility.Visible : Visibility.Collapsed;
            else if (show) b.Visibility = _fsSaved.TryGetValue(b, out var v) ? v : Visibility.Visible;
            else if (!slide) b.Visibility = Visibility.Collapsed;   // 隠すアニメーションのときは、引っ込み終わってから隠す
        }
        if (slide) StartFsSlide(show, from);
        else _fsAnimUntil = 0;
    }

    /// <summary>
    /// 出ているバーをひとかたまりとして、画面の上の外側から下へ／下から上の外側へ滑らせる（文字は縮めず、動くだけ）。
    /// 見た目の位置は RenderTransform で動かし、下のページを押し下げる分は、バーの下側の余白（マイナス）で調整する。
    /// WebView2 の上には他の部品を重ねられないので、バーが動く分だけ、ページも同じ速さで押し下げ／引き上げられる。
    /// </summary>
    private void StartFsSlide(bool show, double from)
    {
        var bars = FsBars.Where(b => b.Visibility == Visibility.Visible && !ReferenceEquals(b, StatusBarBorder)).ToList();
        if (bars.Count == 0) { if (!show) CollapseFsBars(); return; }
        var heights = new double[bars.Count];
        for (int i = 0; i < bars.Count; i++)
        {
            bars[i].Measure(new Size(ActualWidth, double.PositiveInfinity));
            heights[i] = bars[i].DesiredSize.Height;
        }
        if (heights.Sum() < 1) { if (!show) CollapseFsBars(); return; }
        var tail = new double[bars.Count];   // そのバーから下のバーまでの高さの合計
        double acc = 0;
        for (int i = bars.Count - 1; i >= 0; i--) { acc += heights[i]; tail[i] = acc; }

        var moves = new TranslateTransform[bars.Count];
        for (int i = 0; i < bars.Count; i++) { moves[i] = new TranslateTransform(); bars[i].RenderTransform = moves[i]; }
        void Apply(double k)
        {
            _fsSlideK = k;
            for (int i = 0; i < bars.Count; i++)
            {
                bars[i].Margin = new Thickness(0, 0, 0, -(1 - k) * heights[i]);   // 場所を取る高さ
                moves[i].Y = -(1 - k) * tail[i];                                  // 見た目の位置
            }
        }
        Apply(from);

        double to = show ? 1 : 0;
        double ms = Math.Max(1, FsSlideMs * Math.Abs(to - from));   // 途中から向きが変わったときは、残りの分だけ
        var start = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(10) };
        _fsSlideTimer = timer;
        _fsSlideBars = bars;
        _fsAnimUntil = show ? Environment.TickCount64 + (long)ms + 150 : 0;
        timer.Tick += (_, _) =>
        {
            if (_windowClosed) { StopFsSlide(); return; }
            double t = Math.Min(1, (DateTime.UtcNow - start).TotalMilliseconds / ms);
            double e = 1 - Math.Pow(1 - t, 3);   // だんだんゆっくり
            Apply(from + (to - from) * e);
            if (t >= 1)
            {
                StopFsSlide();
                if (!show && !_fsBarsShown) CollapseFsBars();   // 引っ込み終わったバーを隠す
            }
        };
        timer.Start();
    }

    private void CollapseFsBars()
    {
        foreach (var b in FsBars) b.Visibility = Visibility.Collapsed;
    }

    /// <summary>アニメーションを止めて、バーを元の位置・余白に戻す</summary>
    private void StopFsSlide()
    {
        _fsSlideTimer?.Stop();
        _fsSlideTimer = null;
        foreach (var b in _fsSlideBars) { b.Margin = new Thickness(0); b.RenderTransform = Transform.Identity; }
        _fsSlideBars = new();
    }

    /// <summary>全画面中に Ctrl+L などでアドレス欄を使うとき、バーを出しておく</summary>
    private void FsReveal()
    {
        if (WindowStyle != WindowStyle.None || _fsBarsShown || _htmlFsTab != null) return;
        SetFsBars(true);
        UpdateLayout();
    }

    private void FullScreenTick()
    {
        if (_windowClosed || WindowStyle != WindowStyle.None) { _fsTimer.Stop(); return; }
        if (_htmlFsTab != null) return;     // 動画などの全画面中は、上端に寄せてもバーを出さない

        // WebView の上ではWPFのマウス位置が取れないので、Windows に直接カーソル位置を聞く
        var cur = NativeScreen.CursorPos();
        if (cur == null) return;
        var p = PointFromScreen(cur.Value);
        bool inside = p.X >= 0 && p.X <= ActualWidth && p.Y >= 0 && p.Y <= ActualHeight;

        if (!_fsBarsShown)
        {
            if (IsActive && inside && p.Y <= 3) SetFsBars(true, animate: true);   // 上からスッと出す
            return;
        }
        if (Environment.TickCount64 < _fsAnimUntil) return;   // 出てくる途中は、バーの高さが途中なので、隠す判定をしない

        double bottom = 0;
        foreach (var b in FsBars)
            if (b.Visibility == Visibility.Visible && !ReferenceEquals(b, StatusBarBorder))
                bottom = Math.Max(bottom, b.TranslatePoint(new Point(0, b.ActualHeight), this).Y);

        bool busy = FsBars.Any(b => b.IsKeyboardFocusWithin) || HistoryPopup.IsOpen || SuggestPopup.IsOpen;
        if (!inside || p.Y > bottom + 8)
        {
            if (!busy && ++_fsOutside >= 4) SetFsBars(false, animate: true);   // 0.4秒ほど離れたら隠す
        }
        else _fsOutside = 0;
    }

    // ───────── ページ内の全画面表示（YouTube などの動画の全画面ボタン） ─────────

    private BrowserTab? _htmlFsTab;          // いま全画面になっているページのタブ
    private bool _htmlFsOwnsWindowFs;        // この全画面のためにウィンドウも全画面にしたか（終わったら元に戻す）

    private void OnHtmlFullScreen(BrowserTab tab, CoreWebView2 core)
    {
        if (core.ContainsFullScreenElement)
        {
            // 見えていないタブからの全画面要求は受け付けない
            if (tab != _current) { _ = core.ExecuteScriptAsync("document.exitFullscreen()"); return; }
            _htmlFsTab = tab;
            if (WindowStyle != WindowStyle.None)
            {
                _htmlFsOwnsWindowFs = true;
                EnterFullScreen();
                ApplyFullScreenUi();       // バーを隠す
            }
            else SetFsBars(false);         // すでにF11の全画面なら、出ているバーだけ隠す
        }
        else if (tab == _htmlFsTab) LeaveHtmlFullScreen();
    }

    /// <summary>ページに全画面を終えるよう頼む（終わると ContainsFullScreenElementChanged が来て、画面が元に戻る）</summary>
    private void ExitHtmlFullScreen()
    {
        var core = _htmlFsTab?.WebView.CoreWebView2;
        if (core == null) { LeaveHtmlFullScreen(); return; }
        _ = core.ExecuteScriptAsync("document.exitFullscreen && document.exitFullscreen()");
        LeaveHtmlFullScreen();             // イベントを待たずに戻す（待つと、タブ切り替え時に一瞬バーが無い画面が残る）
    }

    private void LeaveHtmlFullScreen()
    {
        _htmlFsTab = null;
        if (_htmlFsOwnsWindowFs)
        {
            _htmlFsOwnsWindowFs = false;
            if (WindowStyle == WindowStyle.None) { ExitFullScreen(); ApplyFullScreenUi(); }
        }
    }

    // ───────── 外からのドラッグ&ドロップ（リンク・ファイルを新しいタブで開く） ─────────

    /// <summary>ドロップされたものから、開けるURL・ファイルを取り出す（無ければ空）</summary>
    private static List<string> DroppedTargets(IDataObject data)
    {
        var list = new List<string>();
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var f in files)
                    if (App.ResolveTarget(f) is { } t) list.Add(t);
                return list;
            }
            // 他のブラウザーからのリンク（UniformResourceLocatorW は UTF-16 の文字列）
            if (data.GetDataPresent("UniformResourceLocatorW") && data.GetData("UniformResourceLocatorW") is MemoryStream ms)
            {
                var url = System.Text.Encoding.Unicode.GetString(ms.ToArray()).TrimEnd('\0').Trim();
                if (url.Length > 0) { list.Add(url); return list; }
            }
            // 文字として渡されたURL（http / https のときだけ。ふつうの文章は開かない）
            if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text)
            {
                text = text.Trim();
                if (!text.Contains('\n') && !text.Contains(' ') &&
                    Uri.TryCreate(text, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
                    list.Add(u.AbsoluteUri);
            }
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.WindowState.DroppedTargets", ignoredEx1); }
        return list;
    }

    /// <summary>ドロップ先が入力欄なら、文字をそのまま入れてもらう（検索ボックスなど）</summary>
    private static bool IsOverTextBox(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            if (d is TextBox) return true;
        return false;
    }

    private void Window_PreviewDragOver(object s, DragEventArgs e)
    {
        // タブやお気に入りの並べ替えは、それぞれの処理に任せる
        if (e.Data.GetDataPresent("NetCompass.Tab") || e.Data.GetDataPresent("NetCompass.Favorite")) { StopDragHover(); return; }
        DragHoverSwitch(e);   // ファイルなどをタブの上で止めたら、そのタブへ移る
        if (IsOverTextBox(e.OriginalSource)) return;
        if (DroppedTargets(e.Data).Count == 0) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void Window_PreviewDrop(object s, DragEventArgs e)
    {
        StopDragHover();
        if (e.Data.GetDataPresent("NetCompass.Tab") || e.Data.GetDataPresent("NetCompass.Favorite")) return;
        if (IsOverTextBox(e.OriginalSource)) return;
        var targets = DroppedTargets(e.Data);
        if (targets.Count == 0) return;
        e.Handled = true;
        _ = OpenTargetsAsync(targets);
    }
}
