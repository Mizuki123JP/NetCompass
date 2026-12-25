using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>MiniView を置く画面の四隅</summary>
public enum MiniCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>
/// MiniView：タブを、右下に出る小さな最前面ウィンドウ（ピクチャーインピクチャー形式）で表示する。
/// ・【廃止】透明度・クリック透過：うまく動作しないため無効化した（該当コードはコメントアウトして残してある）
/// ・四隅へのスナップ：ドラッグで隅に近づけると吸着。タイトルバーのボタンからも配置できる
/// ・複数同時表示：いくつでも開け、空いている隅から順に置く

/// タブの WebView2 をそのまま移すので、ページは読み込み直さない（動画の再生位置・入力中の内容もそのまま）。
/// 「元に戻す」で、いまのウィンドウ（または最後に触ったウィンドウ）の一番右へタブとして戻る
/// </summary>
public partial class MiniViewWindow : Window
{
    private static readonly List<MiniViewWindow> _open = new();
    /// <summary>いま開いている MiniView の数</summary>
    internal static int OpenCount => _open.Count;
    /// <summary>MiniView に出している通常（Stealth 以外）のタブ（セッション保存用）</summary>
    internal static List<BrowserTab> NormalTabs() => _open.Select(m => m.Tab).Where(t => !t.IsStealth).ToList();

    /// <summary>開いているすべての MiniView のタブに、ユーザーエージェントなどの設定を反映する</summary>
    internal static void ApplyUserAgentAll()
    {
        foreach (var m in _open.ToList())
            try { MainWindow.ApplyUserAgent(m.Tab); } catch (Exception ex) { Program.LogIgnored("MiniViewWindow.ApplyUserAgentAll", ex); }
    }

    public BrowserTab Tab { get; }
    private CoreWebView2? _core;
    private bool _leaving;   // 元に戻す途中（閉じても WebView2 を破棄しない）
    private bool _closed;    // ウィンドウが閉じられた（閉じる処理に入った）

    private const double MiniW = 440, MiniH = 300, Gap = 12;
    private const double SnapThreshold = 32;   // 隅に吸着する距離（WPF の座標単位）
    private const int TitleH = 24;

    private static MiniViewWindow? _lastActive;   // 最後に触った MiniView（ホットキーの対象）

    private IntPtr _hwnd;
    // 【廃止】透明度・クリック透過用のフィールド
    // private int _opacityPercent = 100;
    // private bool _clickThrough;
    // private int _ctTicks;
    // private bool _titleHover;        // クリック透過中でも、タイトルバーの上ではマウスを受け付ける
    // private bool _syncingSlider;
    // private long _opacityPopupClosed;
    private long _cornerPopupClosed;
    private Rect? _dest;             // 飛んでいる最中の、行き先の位置（空いている隅を選ぶときに使う）

    // ウォッチ専用の小窓（監視する場所だけを見せる）。通常の MiniView では使わない
    private string? _watchId;
    private string _watchUrl = "", _watchSel = "", _watchLabel = "", _watchNote = "";
    private int _watchIntervalMin = 30;
    private DispatcherTimer? _watchTimer;
    private DateTime _watchCycleStart, _watchFocusDeadline;   // _watchCycleStart: 読み込み直した時刻（間隔が変えられても追従できるように、次の時刻ではなく起点を持つ）
    private bool _watchFocused, _watchCycleReported, _watchBusy, _watchLost;
    private string? _watchLastText;
    private bool _watchDirty;                 // この小窓の中で、前に見た文字と変わった（背景の確認と同じ見え方での確認し直しが必要）
    private DateTime _watchLastForce;         // 確認し直しを頼んだ時刻（頼みすぎないよう、1分あける）
    // 「MiniViewで再生」（動画プレーヤーだけを見せる）。ウォッチ専用の小窓とは同時に使わない
    private bool _videoOnly, _videoBusy;
    private DispatcherTimer? _videoTimer;
    /// <summary>動画プレーヤーだけを見せているか</summary>
    internal bool IsVideoOnly => _videoOnly;
    /// <summary>ウォッチ専用の小窓か（動画だけの表示は、ふつうの MiniView でだけ使う）</summary>
    internal bool IsWatchView => _watchId != null;
    private double _initW = MiniW, _initH = MiniH;   // 最初に置くときの大きさ
    private double _minW = 260, _minH = 160;          // 小さくできる下限
    // 【廃止】クリック透過用タイマー
    // private readonly DispatcherTimer _ctTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };

    private MiniViewWindow(BrowserTab tab)
    {
        InitializeComponent();
        ThemeManager.ApplyChrome(this);   // 表示する前に、タイトルバーの掴める範囲をテーマに合わせる
        // 閉じるボタンの中身は本体用の寸法で描かれるので、MiniView の寸法に合わせる（合わせないと×が右にずれる）
        MiniCloseBtn.SizeChanged += (_, e) =>
        {
            MiniCloseBtn.Resources["NcCapCloseW"] = e.NewSize.Width;
            MiniCloseBtn.Resources["NcCapH"] = e.NewSize.Height;
        };
        TitleBar.SizeChanged += (_, _) => UpdateTitleLayout();
        CapPanel.SizeChanged += (_, _) => UpdateTitleLayout();   // テーマの切り替えでボタンの大きさが変わったとき
        Tab = tab;
        // FindResource で「そのときの色」を取り込むと、テーマを切り替えても変わらない。リソース参照のまま付ける
        TitleBar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "TitleBarActive");
        Activated += (_, _) => { TitleBar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "TitleBarActive"); _lastActive = this; };
        Deactivated += (_, _) => TitleBar.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "TitleBarInactive");
        Closing += (_, _) => OnClosingWindow();
        SourceInitialized += (_, _) => OnSourceInit();
        // 【廃止】透明度・クリック透過
        // _ctTimer.Tick += (_, _) => CtTick();
        // OpacityPopup.Closed += (_, _) => _opacityPopupClosed = Environment.TickCount64;
        CornerPopup.Closed += (_, _) => _cornerPopupClosed = Environment.TickCount64;
    }

    private void OnSourceInit()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        // Ctrl+Shift+Y：MiniView の中では「動画のみ表示 ⇄ ページ全体を表示」の切り替え（ウォッチ専用の小窓では使わない）
        PreviewKeyDown += (_, ke) =>
        {
            var k = ke.Key == Key.ImeProcessed ? ke.ImeProcessedKey : ke.Key;
            if (k == Key.Y && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && !IsWatchView)
            {
                SetVideoOnly(!_videoOnly);
                ke.Handled = true;
            }
        };
        // 【廃止】SetOpacityPercent(App.Settings.Data.MiniViewOpacity, remember: false);   // 最後に使った不透明度で始める
    }

    /// <summary>タブを MiniView で開き、元の表示位置から右下へ飛ばす</summary>
    public static MiniViewWindow Open(BrowserTab tab, Rect from, Window origin, string? watchId = null, bool videoOnly = false)
    {
        var w = new MiniViewWindow(tab)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = from.Left, Top = from.Top,
            Width = Math.Max(from.Width, 1), Height = Math.Max(from.Height, 1),
            MinWidth = 0, MinHeight = 0,
        };
        _open.Add(w);
        if (watchId != null) w.PrepareWatch(watchId);
        // 【廃止】Hotkeys.Ensure();   // 透明度・クリック透過のホットキー
        w.Show();
        w.AttachTab();
        w.StartWatch();
        if (videoOnly && watchId == null) w.SetVideoOnly(true);
        var target = (watchId == null && !videoOnly ? w.SavedPlacement(origin) : null) ?? w.InitialRect(origin);
        _ = w.FlyAsync(target, 320).ContinueWith(_ => w.Dispatcher.BeginInvoke(() => { if (!w._closed) { w.MinWidth = w._minW; w.MinHeight = w._minH; } }));   // 飛んでいる間に閉じられたら触らない（同期の Invoke だと終了時に例外・固まりの恐れ）
        return w;
    }

    /// <summary>NetCompass のウィンドウが閉じたとき：そのウィンドウが受け持っていたタブのイベント処理を外す（戻るときに戻った先でつなぎ直す）</summary>
    public static void OnMainWindowClosed(MainWindow w)
    {
        foreach (var m in _open) if (m.Tab.HostWindow == w) m.Tab.HostWindow = null;
    }

    private void AttachTab()
    {
        var wv = Tab.WebView;
        wv.Visibility = Visibility.Visible;
        if (!Host.Children.Contains(wv)) Host.Children.Add(wv);   // 元に戻すのに失敗して付け直すときにも使う
        _core = wv.CoreWebView2;
        Tab.InMiniView = true;
        if (_core != null)
        {
            _core.Settings.IsStatusBarEnabled = true;   // MiniView にはステータスバーが無いので、WebView2 側の表示を使う
            _core.SourceChanged += Core_SourceChanged;
            _core.HistoryChanged += Core_HistoryChanged;
            _core.DocumentTitleChanged += Core_TitleChanged;
            _core.NavigationCompleted += Core_NavigationCompleted;
            _core.WindowCloseRequested += Core_WindowCloseRequested;
            if (Tab.AppHost == null)   // アプリのページは、アプリ側の処理がそのまま働く
            {
                _core.NewWindowRequested += Core_NewWindowRequested;
                _core.ContextMenuRequested += Core_ContextMenuRequested;
                _core.DownloadStarting += Core_DownloadStarting;
                _core.PermissionRequested += Core_PermissionRequested;
            }
        }
        Tab.PropertyChanged += Tab_PropertyChanged;
        RefreshAll();
    }

    private void DetachHandlers()
    {
        Tab.InMiniView = false;
        if (_core != null)
        {
            _core.SourceChanged -= Core_SourceChanged;
            _core.HistoryChanged -= Core_HistoryChanged;
            _core.DocumentTitleChanged -= Core_TitleChanged;
            _core.NavigationCompleted -= Core_NavigationCompleted;
            _core.NewWindowRequested -= Core_NewWindowRequested;
            _core.WindowCloseRequested -= Core_WindowCloseRequested;
            _core.ContextMenuRequested -= Core_ContextMenuRequested;
            _core.DownloadStarting -= Core_DownloadStarting;
            _core.PermissionRequested -= Core_PermissionRequested;
        }
        Tab.PropertyChanged -= Tab_PropertyChanged;
    }

    // ───────── 表示の更新 ─────────

    /// <summary>タイトルの位置と幅を決める。MetroUI ではウィンドウの中央（ボタンに重なるときは左へ寄せる）</summary>
    private void UpdateTitleLayout()
    {
        double bar = TitleBar.ActualWidth, side = CapPanel.ActualWidth + 4;
        if (bar <= 0) return;
        bool metro = ThemeManager.IsMetro;
        TitleText.FontSize = metro ? 12 : 11;
        double max = Math.Max(0, bar - side - 6), left = 6;
        if (metro)
        {
            TitlePanel.MaxWidth = double.PositiveInfinity;
            TitlePanel.HorizontalAlignment = HorizontalAlignment.Left;
            TitlePanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = Math.Min(TitlePanel.DesiredSize.Width - TitlePanel.Margin.Left - TitlePanel.Margin.Right, max);
            left = Math.Max(6, Math.Min((bar - w) / 2, bar - side - w));
        }
        else TitlePanel.HorizontalAlignment = HorizontalAlignment.Stretch;
        TitlePanel.Margin = new Thickness(left, 0, metro ? 0 : side, 0);
        TitlePanel.MaxWidth = metro ? max : double.PositiveInfinity;
    }

    private void RefreshAll()
    {
        if (!AddressBox.IsKeyboardFocusWithin) AddressBox.Text = CurrentUrl();
        string title = _core != null && !string.IsNullOrWhiteSpace(_core.DocumentTitle) && !Tab.ShowingPortal ? _core.DocumentTitle : Tab.Title;
        // 【廃止】TitleText.Text = _clickThrough ? "【クリック透過】" + title : title;
        if (_watchId != null) title = "ウォッチ: " + _watchLabel + _watchNote;
        TitleText.Text = title;
        UpdateTitleLayout();
        Title = $"{title} - MiniView";
        FavIcon.Source = Tab.Favicon;
        BackBtn.IsEnabled = _core?.CanGoBack == true;
        ForwardBtn.IsEnabled = _core?.CanGoForward == true;
    }

    private string CurrentUrl()
    {
        if (Tab.ShowingStealthStart) return "";
        if (Tab.ShowingPortal) return PortalPage.Marker;
        if (Tab.ErrorUrl != null) return Tab.ErrorUrl;
        return _core?.PageUrl() ?? "";
    }

    private void Core_SourceChanged(object? s, CoreWebView2SourceChangedEventArgs e) => RefreshAll();
    private void Core_HistoryChanged(object? s, object e) => RefreshAll();
    private void Core_TitleChanged(object? s, object e) => RefreshAll();
    private void Core_NavigationCompleted(object? s, CoreWebView2NavigationCompletedEventArgs e) { RefreshAll(); /* 【廃止】if (_clickThrough || _opacityPercent < 100) ApplyLayered(); */ }
    private void Tab_PropertyChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BrowserTab.Favicon) or nameof(BrowserTab.Title)) RefreshAll();
    }

    // MiniView のページから開かれる新しいウィンドウ・タブは、NetCompass のウィンドウで開く
    private void Core_NewWindowRequested(object? s, CoreWebView2NewWindowRequestedEventArgs e)
        => MainWindow.ReturnTarget(Tab.IsStealth).HandleNewWindowFromMini(Tab, e);

    // 右クリックメニュー・ダウンロード・サイトの権限の確認は、通常のウィンドウと同じ NetCompass 独自の見た目で出す
    private void Core_ContextMenuRequested(object? s, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (_core == null || _leaving) return;
        MainWindow.ReturnTarget(Tab.IsStealth).ShowPageContextMenu(Tab, _core, e, this);
    }
    private void Core_DownloadStarting(object? s, CoreWebView2DownloadStartingEventArgs e)
    {
        if (_core == null) return;
        MainWindow.ReturnTarget(Tab.IsStealth).OnDownloadStarting(Tab, _core, e, this);
    }
    private void Core_PermissionRequested(object? s, CoreWebView2PermissionRequestedEventArgs e)
        => MainWindow.ReturnTarget(Tab.IsStealth).OnPermissionRequested(e, this);

    // window.close()：スクリプトで開かれたタブだけ閉じる
    private void Core_WindowCloseRequested(object? s, object e)
    {
        if (Tab.OpenedByScript) Dispatcher.BeginInvoke(new Action(() => { if (!_closed && !Tab.IsProtected) Close(); }));   // 保護中のタブは、ページから閉じさせない
    }

    // ───────── 操作 ─────────

    private void Back_Click(object s, RoutedEventArgs e) { if (_core?.CanGoBack == true) _core.GoBack(); }
    private void Forward_Click(object s, RoutedEventArgs e) { if (_core?.CanGoForward == true) _core.GoForward(); }
    private void Reload_Click(object s, RoutedEventArgs e)
    {
        if (_core == null) return;
        if (Tab.ErrorUrl != null) _core.Navigate(Tab.ErrorUrl);
        else _core.Reload();
    }

    private void AddressBox_GotFocus(object s, KeyboardFocusChangedEventArgs e)
        => Dispatcher.BeginInvoke(new Action(AddressBox.SelectAll), DispatcherPriority.Input);

    private void AddressBox_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { AddressBox.Text = CurrentUrl(); Tab.WebView.Focus(); e.Handled = true; return; }
        if (e.Key != Key.Enter || _core == null) return;
        e.Handled = true;
        var text = AddressBox.Text.Trim();
        if (text.Length == 0 || PortalPage.IsPortal(text)) return;
        if (KeywordSearch.TryMatch(text, App.Settings.Data.SearchKeywords) is { } kw) text = kw.Url;
        var target = UrlHelper.Normalize(text, App.Settings.SearchTemplate);
        if (string.IsNullOrEmpty(target)) return;
        _core.Navigate(target);
        Tab.WebView.Focus();
    }

    private void Min_Click(object s, RoutedEventArgs e) => MinimizeAnimated();

    private bool _minimizing;

    /// <summary>最小化：「元に戻す」と同じように、タスクバーにある NetCompass のボタンへ向けて縮みながら飛んでいき、そこで最小化する。
    /// タスクバーから戻すときは、飛ぶ前の位置・大きさで戻る</summary>
    private void MinimizeAnimated() => AsyncHandler.Run(async () =>
    {
        if (_minimizing || _leaving || WindowState == WindowState.Minimized) return;
        _minimizing = true;
        try
        {
            var hwnd = Hwnd;
            var saved = NativeScreen.GetNormalPlacement(hwnd);   // 最小化から戻る場所（飛ぶ前の位置）
            MinWidth = 0; MinHeight = 0;
            var to = await TaskbarTargetAsync(hwnd);
            if (_leaving) return;
            await FlyAsync(to, 240);
            if (_leaving) return;
            // タスクバーのサムネイルは、最小化する直前のウィンドウの見た目が使われる。縮んだ（44x22）まま最小化すると、右端の「×」しか写らない。
            // そこで、画面の外で元の大きさに戻して、描画されるのを待ってから最小化する（画面には映らない）
            if (saved is { } sr) await RenderOffscreenAsync(sr);
            if (_leaving) return;
            WindowState = WindowState.Minimized;
            if (saved is { } r) NativeScreen.SetNormalPlacement(hwnd, r);   // 縮んだ大きさのまま戻ってしまわないよう、戻る場所を直す
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MiniViewWindow.MinimizeAnimated", ignoredEx1); WindowState = WindowState.Minimized; }
        finally
        {
            MinWidth = _minW; MinHeight = _minH;
            _minimizing = false;
        }
    }, "MiniViewWindow.MinimizeAnimated");

    /// <summary>画面の外（見えない場所）で、指定の大きさ（画面ピクセル単位）に戻して、中身が描画されるまで待つ。最小化のサムネイルを、元の大きさの見た目にするため</summary>
    private async Task RenderOffscreenAsync(NativeScreen.MovingRect r)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double w = Math.Max(_minW, (r.Right - r.Left) / dpi.DpiScaleX), h = Math.Max(_minH, (r.Bottom - r.Top) / dpi.DpiScaleY);
            Width = w; Height = h;
            Left = SystemParameters.VirtualScreenLeft - w - 200;
            Top = SystemParameters.VirtualScreenTop - h - 200;
            UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(80);   // 画面の合成（DWM）が追いつくのを少し待つ
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.RenderOffscreenAsync", ex); }
    }

    /// <summary>飛んでいく先：タスクバーのボタンの上（WPF の座標単位）。ボタンが見つからなければ、タスクバーのある辺の中央あたり</summary>
    private async Task<Rect> TaskbarTargetAsync(IntPtr hwnd)
    {
        const double W = 44, H = 22;
        var mon = NativeScreen.MonitorRect(hwnd) ?? new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        var work = NativeScreen.WorkRect(hwnd) ?? mon;
        var title = Title;
        Rect? btn = null;
        try { btn = await Task.Run(() => TaskbarLocator.FindButton(title, mon)).WaitAsync(TimeSpan.FromMilliseconds(600)); }
        catch (Exception ignoredEx2) { Program.LogIgnored("MiniViewWindow.TaskbarTargetAsync", ignoredEx2); }
        var center = btn is { } b ? new Point(b.Left + b.Width / 2, b.Top + b.Height / 2) : TaskbarLocator.Fallback(mon, work);
        try
        {
            if (PresentationSource.FromVisual(this)?.CompositionTarget is { } ct) center = ct.TransformFromDevice.Transform(center);
        }
        catch (Exception ignoredEx3) { Program.LogIgnored("MiniViewWindow.TaskbarTargetAsync", ignoredEx3); }
        return new Rect(center.X - W / 2, center.Y - H / 2, W, H);
    }
    private void Close_Click(object s, RoutedEventArgs e) => Close();

    /// <summary>元に戻す：いま開いている（または最後に触った）NetCompass の元の位置へ（別のウィンドウなら一番右へ）、タブとして飛んで戻る。読み込み直さない</summary>
    private void Restore_Click(object s, RoutedEventArgs e) => RestoreToMain();

    /// <summary>元に戻す（キャプションボタン・ページの右クリックメニューから）。
    /// 途中で失敗したときは、タブを失わず、もう一度「元に戻す」を押せる状態に戻す</summary>
    public void RestoreToMain() => AsyncHandler.Run(async () =>
    {
        if (_leaving) return;
        _leaving = true;
        if (Tab.AppHost is { } appWindow)
        {
            await ReturnToAppAsync(appWindow);
            return;
        }
        MainWindow? target = null;
        var prevHost = Tab.HostWindow;   // 受け渡しに失敗したとき、元に戻すために控えておく
        bool special = IsWatchView || _videoOnly;   // ウォッチ・動画だけの表示は、位置・大きさを覚えない
        Rect? origRect = null;           // 飛び立つ前の位置・大きさ（失敗して MiniView に残るとき、ここへ戻る）
        bool detached = false;           // タブの WebView2 を MiniView から外したか
        try
        {
            StopWatch(unfocus: true);   // ウォッチ専用の表示を元に戻してから、タブとして戻す
            StopVideoOnly(unfocus: true);   // 動画だけの表示も元に戻す
            target = MainWindow.ReturnTarget(Tab.IsStealth);
            target.RevealHiddenHost();   // 画面に出ない入れ物のウィンドウだったときは、ふつうのウィンドウとして出す
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            origRect = new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            if (!special && origRect is { } placed) RememberPlacement(placed);   // 元に戻すとき、飛び立つ前の位置・大きさを覚える
            MinWidth = 0; MinHeight = 0;
            try
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);   // 新しく開いたウィンドウの配置を待つ
                var to = target.MiniReturnRect(Tab);
                await FlyAsync(to, 280);
            }
            catch (Exception ignoredExFly) { Program.LogIgnored("MiniViewWindow.RestoreToMain.Fly", ignoredExFly); }   // 飛ぶ演出の失敗では、戻す処理を止めない
            // 【廃止】ResetLayers();
            detached = true;
            DetachHandlers();
            Host.Children.Remove(Tab.WebView);
            target.AdoptTab(Tab);
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MiniViewWindow.RestoreToMain", ex);
            await RecoverFromFailedRestoreAsync(target, detached, prevHost, origRect);
            return;
        }
        try { Close(); }   // タブは戻り先に移った。_leaving のままなので、WebView2 は破棄されない
        catch (Exception ignoredExClose) { Program.LogIgnored("MiniViewWindow.RestoreToMain.Close", ignoredExClose); }
    }, "MiniViewWindow.RestoreToMain");

    /// <summary>アプリ（PWA）のページは、タブではなくアプリのウィンドウへ戻す</summary>
    private async Task ReturnToAppAsync(WebAppWindow appWindow)
    {
        try
        {
            StopVideoOnly(unfocus: true);
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            MinWidth = 0; MinHeight = 0;
            try { if (appWindow.ShowForReturn() is { } to) await FlyAsync(to, 280); }
            catch (Exception ex) { Program.LogIgnored("MiniViewWindow.ReturnToApp.Fly", ex); }
            if (_closed)   // 飛んでいる間に閉じられた：アプリごと閉じる
            {
                DetachHandlers();
                Host.Children.Remove(Tab.WebView);
                MainWindow.DisposeMiniWebView(Tab);
                appWindow.CloseFromMini();
                return;
            }
            DetachHandlers();
            Host.Children.Remove(Tab.WebView);
            appWindow.ReturnFromMini();
            Close();
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MiniViewWindow.ReturnToApp", ex);
            _leaving = false;
        }
    }

    /// <summary>元に戻す処理が途中で失敗したとき、タブを失わない状態に戻す。
    /// ① タブがすでに戻り先に入っていれば、MiniView だけ閉じる ② 戻している最中に MiniView が閉じられていたら、閉じるときと同じく破棄する
    /// ③ それ以外は、タブを MiniView に付け直して、もう一度「元に戻す」を押せるようにする</summary>
    private async Task RecoverFromFailedRestoreAsync(MainWindow? target, bool detached, MainWindow? prevHost, Rect? origRect)
    {
        try
        {
            if (detached && target != null && target.OwnsTab(Tab))
            {
                Close();   // _leaving のまま（WebView2 は戻り先のものなので破棄しない）
                return;
            }
            if (detached)
            {
                target?.RollbackAdopt(Tab);   // 受け取りかけた WebView2 を戻り先から外す
                Tab.HostWindow = prevHost;
            }
            if (_closed)
            {
                // 戻している最中に MiniView が閉じられ、戻すこともできなかった：閉じるときと同じく、タブごと破棄する
                DetachHandlers();
                Host.Children.Remove(Tab.WebView);
                MainWindow.DisposeMiniWebView(Tab);   // ダウンロード中なら、終わるまで預かってから破棄する
                MainWindow.CloseHiddenHostIfIdle();
                return;
            }
            try
            {
                DetachHandlers();   // 付け直しで二重に購読しないよう、いったん外す
                AttachTab();
                if (origRect is { } r) await FlyAsync(r, 200);   // 飛び立つ前の位置・大きさへ戻る
            }
            finally
            {
                _leaving = false;   // 再び「元に戻す」を押せる／閉じたときに破棄される状態にする
                MinWidth = _minW; MinHeight = _minH;
            }
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.RecoverFromFailedRestore", ex); }
    }

    private void OnClosingWindow()
    {
        _closed = true;
        if (!_leaving && WindowState != WindowState.Minimized)   // 閉じるとき、位置・大きさを覚える（元に戻すときは、戻す側で覚える）
            RememberPlacement(WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds);
        StopWatch(unfocus: false);
        StopVideoOnly(unfocus: false);
        // 【廃止】_ctTimer.Stop();
        _open.Remove(this);
        if (_lastActive == this) _lastActive = null;
        // 【廃止】if (_open.Count == 0) Hotkeys.Release();
        if (_leaving) return;
        // 閉じる：タブごと閉じる
        // 【廃止】ResetLayers();
        DetachHandlers();
        Host.Children.Remove(Tab.WebView);
        MainWindow.DisposeMiniWebView(Tab);   // ダウンロード中なら、終わるまで預かってから破棄する（閉じるだけで途切れないように）
        MainWindow.CloseHiddenHostIfIdle();
        Tab.AppHost?.CloseFromMini();
    }

    // ───────── ウォッチ専用の小窓 ─────────
    // ウォッチの項目を MiniView で開くと、アドレスバーを隠し、監視する場所だけを見せる小さな窓になる。
    // この小窓が開いている間は、ページを定期的に読み込み直して、値が変わったら項目の値を更新する（バックグラウンドの確認は止まる）。
    // 「元に戻す」で通常のタブとして戻すときは、場所だけを見せる表示を元に戻す

    /// <summary>同じウォッチの小窓がすでに開いていれば前に出して true</summary>
    public static bool ActivateWatch(string id)
    {
        var m = _open.FirstOrDefault(x => x._watchId == id);
        if (m == null) return false;
        if (m.WindowState == WindowState.Minimized) m.WindowState = WindowState.Normal;
        m.Activate();
        return true;
    }

    private void PrepareWatch(string id)
    {
        var it = WatchStore.Get(id);
        if (it == null) return;
        _watchId = id;
        _watchUrl = it.Url;
        _watchSel = it.Selector;
        _watchLabel = it.Label;
        _watchIntervalMin = Math.Max(1, it.IntervalMinutes);
        _initW = 640; _initH = 420;   // 監視する場所が読める大きさ（画面が小さいときは InitialRect が収める）
        _minW = 240; _minH = 120;
        NavBar.Visibility = Visibility.Collapsed;
        WatchService.SetLiveView(id, true);
    }

    private void StartWatch()
    {
        if (_watchId == null) return;
        _watchFocused = false; _watchCycleReported = false; _watchLost = false;
        _watchFocusDeadline = DateTime.UtcNow.AddSeconds(25);
        _watchCycleStart = DateTime.UtcNow;
        Tab.WebView.Visibility = Visibility.Collapsed;   // 場所が決まるまで、ページ全体は見せない
        _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watchTimer.Tick += (_, _) => WatchTick();
        _watchTimer.Start();
        RefreshAll();
    }

    private void WatchTick() => AsyncHandler.Run(async () =>
    {
        if (_watchId == null || _leaving || _core == null || _watchBusy) return;
        _watchBusy = true;
        try
        {
            // 一覧で名前や間隔を変えたとき、ウォッチが削除されたときに追従する
            var live = WatchStore.Get(_watchId);
            if (live == null)
            {
                StopWatch(unfocus: true);   // 削除されたので、ふつうの MiniView に戻す
                RefreshAll();
                return;
            }
            _watchIntervalMin = Math.Max(1, live.IntervalMinutes);
            if (live.Label != _watchLabel) { _watchLabel = live.Label; RefreshAll(); }

            var now = DateTime.UtcNow;
            if (now >= _watchCycleStart.AddMinutes(_watchIntervalMin))
            {
                // 間隔になったので、監視するページを読み込み直す（ページ内のリンクで別のページに移っていても、ここで戻す）
                _watchCycleStart = now;
                _watchFocused = false; _watchCycleReported = false; _watchLost = false;
                _watchFocusDeadline = now.AddSeconds(25);
                _watchNote = "";
                Tab.WebView.Visibility = Visibility.Collapsed;
                _core.Navigate(_watchUrl);
                RefreshAll();
                return;
            }
            var json = await _core.ExecuteScriptAsync(WatchScript.Focus(_watchSel));
            if (_watchId == null || _leaving) return;
            var text = WatchService.ParseExtract(json);
            if (text != null)
            {
                if (!_watchFocused) { _watchFocused = true; Tab.WebView.Visibility = Visibility.Visible; }
                bool wasLost = _watchLost;   // 「場所が見つかりません」から戻ったとき、値が同じでも状態を「見つかった」に戻して報告する
                if (_watchLost) { _watchLost = false; _watchNote = ""; RefreshAll(); }
                // 空の値は、読み込みの途中かもしれないので、ふだんは記録しない。ただし、この回でまだ何も報告しておらず
                // 待ち時間を過ぎても空なら、本当に空として報告する（さもないと「最終確認」が更新されないままになる）
                bool report = text.Length > 0
                    ? (!_watchCycleReported || wasLost || text != _watchLastText)
                    : (!_watchCycleReported && now > _watchFocusDeadline);
                if (report)
                {
                    bool changed = _watchLastText != null && text != _watchLastText;
                    _watchLastText = text;
                    _watchCycleReported = true;
                    // この小窓は、画面の幅や、非表示・翻訳などの状態が背景の確認と違う。ここで読んだ文字をそのまま保存すると、
                    // 背景の確認の値とずれて、内容が同じでも「変化」になるので、保存しない（最終確認の時刻だけ更新する）
                    WatchService.TouchOk(_watchId);
                    if (changed) { _watchDirty = true; _watchNote = $"（{DateTime.Now:HH:mm} 更新）"; RefreshAll(); }
                }
            }
            else if (now > _watchFocusDeadline)
            {
                // 場所が見つからない：ページ全体を見せて、見つからないことを知らせる
                if (!_watchFocused) { _watchFocused = true; Tab.WebView.Visibility = Visibility.Visible; }
                if (!_watchCycleReported)
                {
                    // 見ている（前面で、最小化されていない）ときは記録だけ。見ていないときは、背景の確認と同じ方法で
                    // 確かめ直し、読み込めない・見つからないが続けば通知する。確認中で頼めなかったときは、次の回にやり直す
                    bool looking = IsActive && WindowState != WindowState.Minimized;
                    if (looking) WatchService.ApplyResult(_watchId, "notfound", null, silent: true);
                    else if (!WatchService.CheckFromLiveView(_watchId, false)) return;
                    _watchCycleReported = true;
                    _watchLost = true;
                    _watchNote = "（場所が見つかりません）";
                    RefreshAll();
                }
            }
            // 小窓で変化に気づいたとき（基準の値がまだ無いときも）は、背景の確認と同じ見え方で確認し直してもらう。
            // 見ている（前面で、最小化されていない）ときは通知せずに値だけ更新し、見ていないときは通知する
            if ((_watchDirty || live.LastText == null) && DateTime.UtcNow - _watchLastForce >= TimeSpan.FromSeconds(60))
            {
                bool looking = IsActive && WindowState != WindowState.Minimized;
                if (WatchService.CheckFromLiveView(_watchId, looking)) { _watchDirty = false; _watchLastForce = DateTime.UtcNow; }
            }
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.WatchTick", ex); }
        finally { _watchBusy = false; }
    }, "MiniViewWindow.WatchTick");

    // ───────── 動画だけを見せる（MiniViewで再生） ─────────

    /// <summary>動画プレーヤーだけの表示に切り替える／ページ全体の表示に戻す（右クリックメニューから）</summary>
    internal void SetVideoOnly(bool on)
    {
        if (_closed || _leaving || _watchId != null || on == _videoOnly) return;
        _videoOnly = on;
        _videoTimer?.Stop();
        _videoTimer = null;
        if (on)
        {
            // ページ内で動画が切り替わっても（次の動画・再読み込み）追従できるよう、1秒ごとにかけ直す（何度かけても結果は同じ）
            _videoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _videoTimer.Tick += (_, _) => VideoTick();
            _videoTimer.Start();
            VideoTick();
            // 動画だけにしたら、ウィンドウの形も動画の縦横比に合わせて黒帯をなくす（飛んでいく演出と動画の読み込みを待ってから）
            _ = AutoFitAspectAsync();
        }
        else
        {
            try { _ = _core?.ExecuteScriptAsync(VideoOnlyScript.Remove); }
            catch (Exception ex) { Program.LogIgnored("MiniViewWindow.SetVideoOnly", ex); }
        }
    }

    private void VideoTick() => AsyncHandler.Run(async () =>
    {
        if (!_videoOnly || _leaving || _closed || _core == null || _videoBusy) return;
        _videoBusy = true;
        try { await _core.ExecuteScriptAsync(VideoOnlyScript.Apply); }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.VideoTick", ex); }
        finally { _videoBusy = false; }
    }, "MiniViewWindow.VideoTick");

    /// <summary>動画だけの表示を終える。unfocus=true のときは、ページの表示も元に戻す（タブとして戻すとき）</summary>
    private void StopVideoOnly(bool unfocus)
    {
        if (!_videoOnly) return;
        _videoOnly = false;
        _videoTimer?.Stop();
        _videoTimer = null;
        if (!unfocus) return;
        try { _ = _core?.ExecuteScriptAsync(VideoOnlyScript.Remove); }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.StopVideoOnly", ex); }
    }

    /// <summary>ウォッチ専用の動作を終える。unfocus=true のときは、場所だけを見せる表示も元に戻す（タブとして戻すとき）</summary>
    private void StopWatch(bool unfocus)
    {
        if (_watchId == null) return;
        var id = _watchId;
        _watchId = null;
        _watchTimer?.Stop();
        _watchTimer = null;
        WatchService.SetLiveView(id, false);
        if (!unfocus) return;
        try
        {
            Tab.WebView.Visibility = Visibility.Visible;
            _ = _core?.ExecuteScriptAsync(WatchScript.Unfocus);
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.StopWatch", ex); }
    }

    // ───────── 位置とアニメーション ─────────

    private IntPtr Hwnd => _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;

    /// <summary>モニターの作業領域（タスクバーを除く）を WPF の座標単位で返す。hwnd を渡すとそのウィンドウがあるモニター</summary>
    private Rect WorkAreaDip(IntPtr hwnd)
    {
        Rect work = SystemParameters.WorkArea;
        try
        {
            if (NativeScreen.WorkRect(hwnd) is { } px && PresentationSource.FromVisual(this)?.CompositionTarget is { } ct)
            {
                var m = ct.TransformFromDevice;
                work = new Rect(m.Transform(px.TopLeft), m.Transform(px.BottomRight));
            }
        }
        catch (Exception ignoredEx5) { Program.LogIgnored("MiniViewWindow.WorkAreaDip", ignoredEx5); }
        return work;
    }

    private static Rect CornerTarget(Rect work, MiniCorner c, double w, double h)
    {
        bool left = c is MiniCorner.TopLeft or MiniCorner.BottomLeft;
        bool top = c is MiniCorner.TopLeft or MiniCorner.TopRight;
        return new Rect(left ? work.Left + Gap : work.Right - Gap - w,
                        top ? work.Top + Gap : work.Bottom - Gap - h, w, h);
    }

    /// <summary>この MiniView が（飛んでいる途中なら行き先に）占める範囲</summary>
    private Rect Occupied() => _dest ?? new Rect(Left, Top, ActualWidth, ActualHeight);

    // ───────── サイトごとの位置・大きさの記憶 ─────────

    /// <summary>このタブのサイト（ホスト名）。記憶しないとき（Stealth・ホスト名の無いページ）は null</summary>
    private string? PlacementKey()
    {
        try
        {
            if (Tab.IsStealth) return null;
            var src = (_core ?? Tab.WebView.CoreWebView2)?.Source;
            if (src != null && Uri.TryCreate(src, UriKind.Absolute, out var u) && u.Host.Length > 0) return u.Host.ToLowerInvariant();
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.PlacementKey", ex); }
        return null;
    }

    /// <summary>いまの位置・大きさを、このサイトのものとして覚える（飛んでいる最中・最小化中・動画だけ／ウォッチの表示のときは覚えない）</summary>
    private void RememberPlacement(Rect r)
    {
        try
        {
            if (IsWatchView || _videoOnly || _minimizing || _dest != null) return;
            if (r.IsEmpty || r.Width < 100 || r.Height < 60) return;
            var key = PlacementKey();
            if (key == null) return;
            var map = App.Settings.Data.MiniViewPlacements;
            map.Remove(key);   // 入れ直して、新しく使ったものを後ろへ
            map[key] = new[] { Math.Round(r.Left), Math.Round(r.Top), Math.Round(r.Width), Math.Round(r.Height) };
            while (map.Count > SettingsData.MiniViewPlacementMax) map.Remove(map.Keys.First());
            App.Settings.Save();
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.RememberPlacement", ex); }
    }

    /// <summary>このサイトで前に使った位置・大きさ（画面の外に出ないよう直す）。無ければ null。
    /// 同じ場所に別の MiniView が開いているときは、大きさだけを使って、空いている隅に置く</summary>
    private Rect? SavedPlacement(Window origin)
    {
        try
        {
            var key = PlacementKey();
            if (key == null || !App.Settings.Data.MiniViewPlacements.TryGetValue(key, out var v) || v is not { Length: 4 }) return null;
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            double w = Math.Clamp(v[2], _minW, Math.Max(_minW, vs.Width)), h = Math.Clamp(v[3], _minH, Math.Max(_minH, vs.Height));
            double x = Math.Clamp(v[0], vs.Left, Math.Max(vs.Left, vs.Right - w)), y = Math.Clamp(v[1], vs.Top, Math.Max(vs.Top, vs.Bottom - h));
            var r = new Rect(x, y, w, h);
            var probe = r; probe.Inflate(-8, -8);
            if (_open.Any(o => o != this && o.WindowState != WindowState.Minimized && o.Occupied().IntersectsWith(probe)))
            {
                _initW = w; _initH = h;
                return null;   // 重なるので、前回の大きさのまま、空いている隅へ
            }
            return r;
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.SavedPlacement", ex); return null; }
    }

    /// <summary>新しい MiniView の置き場所：元のウィンドウがあるモニターの、右下 → 左下 → 右上 → 左上のうち、他の MiniView と重ならない隅。
    /// 4つとも埋まっていれば、右下から少しずつずらして重ねる</summary>
    private Rect InitialRect(Window origin)
    {
        IntPtr oh;
        try { oh = new WindowInteropHelper(origin.IsLoaded && origin is not MainWindow { IsHiddenHost: true } ? origin : this).Handle; } catch (Exception ignoredEx6) { Program.LogIgnored("MiniViewWindow.InitialRect", ignoredEx6); oh = Hwnd; }
        var work = WorkAreaDip(oh);
        var others = _open.Where(o => o != this && o.WindowState != WindowState.Minimized).Select(o => o.Occupied()).ToList();
        foreach (var c in new[] { MiniCorner.BottomRight, MiniCorner.BottomLeft, MiniCorner.TopRight, MiniCorner.TopLeft })
        {
            var t = CornerTarget(work, c, _initW, _initH);
            var probe = t; probe.Inflate(-8, -8);
            if (!others.Any(o => o.IntersectsWith(probe))) return t;
        }
        double off = (others.Count % 6) * 28;
        return new Rect(work.Right - _initW - Gap - off, work.Bottom - _initH - Gap - off, _initW, _initH);
    }

    // ───────── 四隅へのスナップ ─────────

    /// <summary>指定の隅へ、いまの大きさのまま滑らかに移す（ボタン・右クリックメニューから）</summary>
    public void SnapToCorner(MiniCorner c)
    {
        if (_leaving) return;
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        var work = WorkAreaDip(Hwnd);
        double w = Math.Min(ActualWidth > 0 ? ActualWidth : Width, work.Width - Gap * 2);
        double h = Math.Min(ActualHeight > 0 ? ActualHeight : Height, work.Height - Gap * 2);
        _ = FlyAsync(CornerTarget(work, c, w, h), 200);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 最小化（タイトルバーのボタン・タスクバーのボタン・Alt+Space など）：タスクバーのボタンへ向けて飛ばす
        if (msg == 0x0112 /* WM_SYSCOMMAND */ && (wParam.ToInt64() & 0xFFF0) == 0xF020 /* SC_MINIMIZE */ && !_minimizing && !_leaving)
        {
            handled = true;
            Dispatcher.BeginInvoke(new Action(MinimizeAnimated));
            return IntPtr.Zero;
        }
        // ドラッグで動かしている最中（WM_MOVING）：隅に近づいたら吸着させる。Ctrl を押している間は吸着しない
        if (msg == 0x0216 && !_leaving && !NativeScreen.CtrlDown())
        {
            try
            {
                var r = Marshal.PtrToStructure<NativeScreen.MovingRect>(lParam);
                if (TrySnapMoving(ref r))
                {
                    Marshal.StructureToPtr(r, lParam, false);
                    handled = true;
                    return new IntPtr(1);
                }
            }
            catch (Exception ignoredEx7) { Program.LogIgnored("MiniViewWindow.WndProc", ignoredEx7); }
        }
        return IntPtr.Zero;
    }

    private bool TrySnapMoving(ref NativeScreen.MovingRect r)
    {
        if (NativeScreen.WorkRectFromRect(r.Left, r.Top, r.Right, r.Bottom) is not { } work) return false;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int gap = (int)Math.Round(Gap * scale), thr = (int)Math.Round(SnapThreshold * scale);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w > work.Width - gap * 2 || h > work.Height - gap * 2) return false;
        int xl = (int)work.Left + gap, xr = (int)work.Right - gap - w;
        int yt = (int)work.Top + gap, yb = (int)work.Bottom - gap - h;
        int dxl = Math.Abs(r.Left - xl), dxr = Math.Abs(r.Left - xr);
        int dyt = Math.Abs(r.Top - yt), dyb = Math.Abs(r.Top - yb);
        bool nearX = Math.Min(dxl, dxr) <= thr, nearY = Math.Min(dyt, dyb) <= thr;
        if (!nearX || !nearY) return false;   // 縦と横の両方が隅に近いときだけ吸着する
        r.Left = dxl <= dxr ? xl : xr;
        r.Top = dyt <= dyb ? yt : yb;
        r.Right = r.Left + w;
        r.Bottom = r.Top + h;
        return true;
    }

    // 【廃止】透明度（不透明度）・ページへの反映。うまく動作しないため無効化
//    // ───────── 透明度 ─────────

//    public int OpacityPercent => _opacityPercent;

//    /// <summary>不透明度を設定する（20〜100%）。remember を true にすると、次に開く MiniView の初期値としても覚える</summary>
//    public void SetOpacityPercent(int percent, bool remember = true)
//    {
//        percent = Math.Clamp(percent, 20, 100);
//        _opacityPercent = percent;
//        ApplyLayered();
//        _syncingSlider = true;
//        try { OpacitySlider.Value = percent; } finally { _syncingSlider = false; }
//        OpacityText.Text = $"不透明度  {percent}%";
//        if (remember) ScheduleSaveOpacity(percent);
//    }

//    private static DispatcherTimer? _saveTimer;
//    private static int _pendingOpacity;
//    private static void ScheduleSaveOpacity(int percent)
//    {
//        _pendingOpacity = percent;
//        if (_saveTimer == null)
//        {
//            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
//            _saveTimer.Tick += (_, _) =>
//            {
//                _saveTimer!.Stop();
//                App.Settings.Data.MiniViewOpacity = _pendingOpacity;
//                App.Settings.Save();
//            };
//        }
//        _saveTimer.Stop();
//        _saveTimer.Start();   // スライダーを動かしている間は書き込まず、止まってから保存する
//    }

//    private readonly List<IntPtr> _blocked = new();   // クリック透過のあいだ、マウスを受け取らないようにしたページのウィンドウ

//    private void ApplyLayered()
//    {
//        var hwnd = Hwnd;
//        if (hwnd == IntPtr.Zero) return;
//        byte alpha = (byte)Math.Round(255.0 * _opacityPercent / 100.0);
//        bool through = _clickThrough && !_titleHover;
//        // レイヤード属性は、必要なとき（不透明度が100%未満、またはクリック透過中）だけ付ける。
//        // クリック透過中にタイトルバーへマウスが乗ったときは、属性は付けたまま、マウスの素通りだけ止める
//        int err = NativeScreen.ApplyLayered(hwnd, alpha, through, _opacityPercent < 100 || _clickThrough);
//        if (err != 0) Log($"透明度の設定に失敗しました (Win32 エラー {err})");
//        ApplyPage(alpha, through);
//    }

//    /// <summary>ページ部分（WebView2）にも、不透明度とクリック透過を届ける。
//    /// 不透明度は、WebView2 を載せている入れ物のウィンドウにかける。クリック透過は、Chromium のウィンドウを無効にして、クリックが背後へ抜けるようにする</summary>
//    private void ApplyPage(byte alpha, bool through)
//    {
//        var hwnd = Hwnd;
//        if (hwnd == IntPtr.Zero) return;
//        try
//        {
//            int err = NativeScreen.SetPageLayer(hwnd, alpha, _opacityPercent < 100, through && _opacityPercent < 100);
//            if (err != 0) Log($"ページの透明度の設定に失敗しました (Win32 エラー {err})");
//            NativeScreen.SetPageInputBlocked(hwnd, _clickThrough, _blocked);
//        }
//        catch (Exception ex) { Log("ページへの反映で例外: " + ex.Message); }
//    }

//    /// <summary>ウィンドウ（ページ含む）に掛けた不透明度・クリック透過をすべて元に戻す。ページを NetCompass へ戻す前・閉じる前に必ず呼ぶ
//    /// （入れ物のウィンドウはタブと一緒に引き継がれるので、掛けたままだと戻った先でページが見えなくなる）</summary>
//    private void ResetLayers()
//    {
//        var hwnd = Hwnd;
//        if (hwnd == IntPtr.Zero) return;
//        try
//        {
//            NativeScreen.SetPageInputBlocked(hwnd, false, _blocked);
//            NativeScreen.SetPageLayer(hwnd, 255, false, false);
//            NativeScreen.ApplyLayered(hwnd, 255, false, false);
//        }
//        catch (Exception ignoredEx8) { Program.LogIgnored("MiniViewWindow.TrySnapMoving", ignoredEx8); }
//    }

    private static readonly HashSet<string> _logged = new();
    /// <summary>うまく動かないときの手がかり（%LocalAppData%\NetCompass\miniview.log）。同じ内容は一度だけ書く</summary>
    private static void Log(string msg)
    {
        try
        {
            if (!_logged.Add(msg)) return;
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetCompass");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "miniview.log");
            // 上限（256KB）を超えたら、前の分を1つだけ残して作り直す
            if (new System.IO.FileInfo(path) is { Exists: true, Length: > 256 * 1024 }) System.IO.File.Move(path, path + ".old", overwrite: true);
            System.IO.File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\r\n");
        }
        catch (Exception ignoredEx9) { Program.LogIgnored("MiniViewWindow.Log", ignoredEx9); }
    }

    private bool PopupJustClosed(long closedAt) => Environment.TickCount64 - closedAt < 250;   // ボタンを押して閉じた直後に開き直さない

    // 【廃止】透明度ボタン・スライダーのハンドラー
//    private void Opacity_Click(object s, RoutedEventArgs e)
//    {
//        if (PopupJustClosed(_opacityPopupClosed)) return;
//        OpacityPopup.IsOpen = true;
//    }
//    private void OpacitySlider_ValueChanged(object s, RoutedPropertyChangedEventArgs<double> e)
//    {
//        if (_syncingSlider || !IsLoaded) return;
//        SetOpacityPercent((int)Math.Round(e.NewValue));
//    }
//    private void OpacityReset_Click(object s, RoutedEventArgs e) => SetOpacityPercent(100);

    // 【廃止】クリック透過。うまく動作しないため無効化
//    // ───────── クリック透過 ─────────

//    public bool ClickThrough => _clickThrough;

//    /// <summary>クリック透過のオン・オフ。オンの間、ページ部分のクリック・ホイールは背後のウィンドウへ届く。
//    /// タイトルバーの上にマウスがあるときだけは、この MiniView が受け取る（ボタンの操作・移動ができる）</summary>
//    public void SetClickThrough(bool on)
//    {
//        if (_leaving || _clickThrough == on) return;
//        _clickThrough = on;
//        _titleHover = on && IsCursorOnTitleBar();
//        if (on) _ctTimer.Start(); else _ctTimer.Stop();
//        if (on) ClickThroughBtn.Background = (System.Windows.Media.Brush)FindResource("CapBtnPressed");
//        else ClickThroughBtn.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
//        ApplyLayered();
//        RefreshAll();
//    }

//    private bool IsCursorOnTitleBar()
//    {
//        if (NativeScreen.CursorPos() is not { } c || NativeScreen.WindowRect(Hwnd) is not { } r) return false;
//        double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
//        return c.X >= r.Left && c.X < r.Right && c.Y >= r.Top && c.Y < r.Top + (TitleH + 1) * scale;
//    }

//    private void CtTick()
//    {
//        if (!_clickThrough || _leaving) return;
//        if (NativeScreen.LeftButtonDown()) return;   // ドラッグ・クリックの最中は切り替えない
//        bool over = IsCursorOnTitleBar();
//        if (over == _titleHover)
//        {
//            // WebView2 は子ウィンドウを作り直すことがあるので、ときどき設定し直す
//            if (++_ctTicks % 12 == 0) ApplyPage((byte)Math.Round(255.0 * _opacityPercent / 100.0), !_titleHover);
//            return;
//        }
//        _titleHover = over;
//        ApplyLayered();
//    }

//    private void ClickThrough_Click(object s, RoutedEventArgs e) => SetClickThrough(!_clickThrough);

    // ───────── アスペクト比に合わせる ─────────

    /// <summary>動画の縦横比に、ウィンドウの形を合わせる（動画が無いときは何もしない）</summary>
    private void Aspect_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(() => FitToVideoAsync(beep: true), "MiniViewWindow.Aspect_Click");

    private async Task AutoFitAspectAsync()
    {
        try
        {
            await Task.Delay(700);
            if (_videoOnly && !_closed && !_leaving) await FitToVideoAsync(beep: false);
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.AutoFitAspectAsync", ex); }
    }

    /// <summary>動画の縦横比を調べて、ウィンドウの形を合わせる。動画が無ければ beep=true のときだけ音で知らせる</summary>
    private async Task FitToVideoAsync(bool beep)
    {
        if (_leaving || _closed || _core == null) return;
        try
        {
            string r = await _core.ExecuteScriptAsync(VideoOnlyScript.Aspect);
            var m = System.Text.RegularExpressions.Regex.Match(r, @"(\d+(?:\.\d+)?):(\d+(?:\.\d+)?)");
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            if (!m.Success
                || !double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, ci, out var vw)
                || !double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, ci, out var vh)
                || vw <= 0 || vh <= 0)
            {
                if (beep) System.Media.SystemSounds.Beep.Play();   // このページに動画が無い
                return;
            }
            FitAspect(vw / vh);
        }
        catch (Exception ex) { Program.LogIgnored("MiniViewWindow.FitToVideoAsync", ex); }
    }

    /// <summary>動画の表示部分が縦横比 ratio（幅/高さ）になるよう、幅は保ったまま高さを変える。
    /// 大きくなりすぎるときは画面に収まるよう縮める。広がる向きは、いまいる隅（左右・上下）の反対側</summary>
    private void FitAspect(double ratio)
    {
        if (_leaving || ratio < 0.2 || ratio > 5) return;
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        var work = WorkAreaDip(Hwnd);
        double curW = ActualWidth > 0 ? ActualWidth : Width, curH = ActualHeight > 0 ? ActualHeight : Height;
        // 動画の表示部分（Host）以外の分：タイトルバー・アドレスバー・枠
        double chromeW = Math.Max(0, curW - Host.ActualWidth), chromeH = Math.Max(0, curH - Host.ActualHeight);
        double maxW = work.Width - Gap * 2, maxH = work.Height - Gap * 2;
        double w = Math.Min(curW, maxW);
        double h = (w - chromeW) / ratio + chromeH;
        if (h > maxH) { h = maxH; w = (h - chromeH) * ratio + chromeW; }
        if (w < _minW) { w = _minW; h = (w - chromeW) / ratio + chromeH; }   // 小さくなりすぎないように
        if (h < _minH) { h = _minH; w = (h - chromeH) * ratio + chromeW; }
        w = Math.Min(w, maxW); h = Math.Min(h, maxH);
        double cx = Left + curW / 2, cy = Top + curH / 2;
        double left = cx < work.Left + work.Width / 2 ? Left : Left + curW - w;   // 左側にいれば左端、右側にいれば右端をそのまま
        double top = cy < work.Top + work.Height / 2 ? Top : Top + curH - h;      // 上側にいれば上端、下側にいれば下端をそのまま
        left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - w));
        top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - h));
        _ = FlyAsync(new Rect(left, top, w, h), 200);
    }

    // ───────── 四隅ボタン ─────────

    private void Corner_Click(object s, RoutedEventArgs e)
    {
        if (PopupJustClosed(_cornerPopupClosed)) return;
        CornerPopup.IsOpen = true;
    }
    private void CornerPick_Click(object s, RoutedEventArgs e)
    {
        CornerPopup.IsOpen = false;
        if (s is FrameworkElement { Tag: string tag } && Enum.TryParse<MiniCorner>(tag, out var c)) SnapToCorner(c);
    }

    // ───────── 複数の MiniView・ホットキー ─────────

    // 【廃止】透明度・クリック透過のホットキーと、その対象の選択
//    /// <summary>ホットキーの対象：マウスが乗っている MiniView、無ければ最後に触ったもの</summary>
//    private static MiniViewWindow? HotkeyTarget()
//    {
//        if (NativeScreen.CursorPos() is { } c)
//        {
//            for (int i = _open.Count - 1; i >= 0; i--)
//            {
//                var w = _open[i];
//                if (w.WindowState == WindowState.Minimized || w._leaving) continue;
//                if (NativeScreen.WindowRect(w.Hwnd) is { } r && r.Contains(c)) return w;
//            }
//        }
//        if (_lastActive != null && _open.Contains(_lastActive)) return _lastActive;
//        return _open.LastOrDefault();
//    }

//    private static void ToggleClickThroughAll()
//    {
//        bool any = _open.Any(w => w._clickThrough);
//        foreach (var w in _open.ToList()) w.SetClickThrough(!any);   // ひとつでもオンならすべてオフ、すべてオフならすべてオン
//    }

//    private static void AdjustOpacity(int delta)
//    {
//        var w = HotkeyTarget();
//        w?.SetOpacityPercent(w._opacityPercent + delta);
//    }

//    /// <summary>MiniView が開いている間だけ有効な、どのアプリを使っていても効くショートカット
//    /// （Ctrl+Alt+T：クリック透過の切り替え / Ctrl+Alt+PageUp・PageDown：不透明度を上げる・下げる）</summary>
//    private static class Hotkeys
//    {
//        private const int WM_HOTKEY = 0x0312;
//        private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
//        private const int IdClickThrough = 0xC501, IdOpacityUp = 0xC502, IdOpacityDown = 0xC503;
//        private static HwndSource? _src;

//        public static void Ensure()
//        {
//            if (_src != null) return;
//            try
//            {
//                var p = new HwndSourceParameters("NetCompassMiniViewHotkeys") { ParentWindow = new IntPtr(-3 /* HWND_MESSAGE */), WindowStyle = 0 };
//                _src = new HwndSource(p);
//                _src.AddHook(Hook);
//                // 他のアプリが使っていて登録できないときは、黙って諦める（ボタンからは操作できる）
//                NativeScreen.RegisterHotKey(_src.Handle, IdClickThrough, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x54 /* T */);
//                NativeScreen.RegisterHotKey(_src.Handle, IdOpacityUp, MOD_CONTROL | MOD_ALT, 0x21 /* VK_PRIOR (PageUp) */);
//                NativeScreen.RegisterHotKey(_src.Handle, IdOpacityDown, MOD_CONTROL | MOD_ALT, 0x22 /* VK_NEXT (PageDown) */);
//            }
//            catch (Exception ignoredEx10) { Program.LogIgnored("MiniViewWindow.CornerPick_Click", ignoredEx10); }
//        }

//        public static void Release()
//        {
//            if (_src == null) return;
//            try
//            {
//                NativeScreen.UnregisterHotKey(_src.Handle, IdClickThrough);
//                NativeScreen.UnregisterHotKey(_src.Handle, IdOpacityUp);
//                NativeScreen.UnregisterHotKey(_src.Handle, IdOpacityDown);
//                _src.RemoveHook(Hook);
//                _src.Dispose();
//            }
//            catch (Exception ignoredEx11) { Program.LogIgnored("MiniViewWindow.CornerPick_Click", ignoredEx11); }
//            _src = null;
//        }

//        private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
//        {
//            if (msg != WM_HOTKEY) return IntPtr.Zero;
//            handled = true;
//            switch (wParam.ToInt32())
//            {
//                case IdClickThrough: ToggleClickThroughAll(); break;
//                case IdOpacityUp: AdjustOpacity(+5); break;
//                case IdOpacityDown: AdjustOpacity(-5); break;
//                default: handled = false; break;
//            }
//            return IntPtr.Zero;
//        }
//    }

    /// <summary>ウィンドウを、指定の位置・大きさまで滑らかに動かす</summary>
    private DispatcherTimer? _flyTimer;
    private TaskCompletionSource? _flyTcs;

    private Task FlyAsync(Rect to, int ms)
    {
        _flyTimer?.Stop();            // 飛んでいる途中で別の場所を指定されたら、前の動きは打ち切る
        _flyTcs?.TrySetResult();
        var tcs = new TaskCompletionSource();
        _flyTcs = tcs;
        _dest = to;
        var from = new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
        var start = DateTime.UtcNow;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(10) };
        _flyTimer = timer;
        timer.Tick += (_, _) =>
        {
            double t = Math.Min(1, (DateTime.UtcNow - start).TotalMilliseconds / ms);
            double k = 1 - Math.Pow(1 - t, 3);   // だんだんゆっくり
            Left = from.Left + (to.Left - from.Left) * k;
            Top = from.Top + (to.Top - from.Top) * k;
            Width = Math.Max(1, from.Width + (to.Width - from.Width) * k);
            Height = Math.Max(1, from.Height + (to.Height - from.Height) * k);
            if (t >= 1) { timer.Stop(); _dest = null; tcs.TrySetResult(); }
        };
        timer.Start();
        return tcs.Task;
    }
}
