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

/// <summary>履歴ドロップダウンの1行分</summary>
public class HistoryItem
{
    public int EntryId { get; set; }
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Marker { get; set; } = "";   // ◀ 戻る側 / ● 現在 / ▶ 進む側 / ◁ 休止前の履歴
    /// <summary>休止前に控えた履歴の1件のとき、その内容（WebView2 の履歴の項目のときは null）</summary>
    public SavedHistoryEntry? Saved { get; set; }
}

public partial class MainWindow : Window
{
    private readonly ObservableCollection<BrowserTab> _tabs = new();
    private readonly List<ClosedTab> _closed = new();   // 閉じたタブ（新しい順）

    // 開き直すときに元の位置へ戻すための控え。左右のタブは Key で覚える（開き直したタブは同じ Key を引き継ぐ）
    private sealed record ClosedTab(string Url, int Index, object Key, object? Left, object? Right, TabGroup? Group)
    {
        public string Title { get; init; } = "";
        public object? Opener { get; init; }
        public List<SavedHistoryEntry> History { get; set; } = new();
    }

    private ClosedTab MakePlacement(BrowserTab tab, string url)
    {
        int index = _tabs.IndexOf(tab);
        return new ClosedTab(url, index, tab.Key,
            index > 0 ? _tabs[index - 1].Key : null,
            index < _tabs.Count - 1 ? _tabs[index + 1].Key : null,
            tab.Group);
    }
    private static Task<CoreWebView2Environment>? _envTask;   // 作成は1回だけ（同時に呼ばれても、同じ作成を待つ）
    private static readonly object _envGate = new();
    private BrowserTab? _current;
    private readonly DispatcherTimer _sleepTimer = new() { Interval = TimeSpan.FromMinutes(1) };   // 使っていないタブを休止するかの確認

    /// <summary>Stealth ウィンドウ（InPrivate）か。このウィンドウのタブはすべて Stealth になる</summary>
    public bool IsStealth { get; }
    private readonly string? _initialUrl;   // Stealth ウィンドウを開くときに、最初に開くURL
    // Stealth の間だけ覚えておく権限の答え（"オリジン|種類" → 許可/ブロック）。Stealth をすべて閉じると消える
    private static readonly Dictionary<string, bool> _stealthPerms = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow() : this(false) { }

    public MainWindow(bool stealth, string? initialUrl = null, bool empty = false)
    {
        IsStealth = stealth;
        _empty = empty;
        _initialUrl = initialUrl;
        // WebView2 の環境の作成（ブラウザープロセスの起動）を、画面の組み立てと並べて先に始める（v1.10.1）。
        // 最初のタブの準備で待つ時間が短くなる。失敗の案内は、これまでと同じ（GetEnvAsync の中で出す）
        _ = GetEnvAsync().ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        InitializeComponent();
        ApplyToolbarLayout();
        SetupNavNewTab();
        AnnouncementStore.Changed += OnAnnouncementStoreChanged;
        Closed += (_, _) => AnnouncementStore.Changed -= OnAnnouncementStoreChanged;
        Loaded += (_, _) => UpdateAnnouncementsMenu();
        Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(AskReportConsent), DispatcherPriority.ApplicationIdle);
        InitStatusReset();
        InitDomainHighlight();
        Loaded += (_, _) => Updater.MarkStartupSucceeded();
        StatusBarBorder.IsVisibleChanged += (_, _) => { foreach (var t in _tabs) SyncWebStatusBar(t); };
        DownloadTaskbar.Attach(this);   // ダウンロードの進み具合を、タスクバーのアイコンに出す
        LoadWindowBounds();
        if (IsStealth)
        {
            StealthBadge.Visibility = Visibility.Visible;
            Title = "Stealth - NetCompass";
            Loaded += (_, _) => TintStealthTitleBar();
            Closed += (_, _) => OnStealthWindowClosed();
        }
        _fsTimer.Tick += (_, _) => FullScreenTick();
        // タブの一覧と、その末尾の「＋」ボタンを同じ並びに入れる（多段のときは最後の段の末尾に付く）
        TabList.ItemsSource = new CompositeCollection
        {
            new CollectionContainer { Collection = _tabs },
            CreateNewTabButton(),
        };
        TabBarGrid.PreviewMouseWheel += TabBar_MouseWheel;
        InitTabGroups();
        InitTheme();
        InitMenuBar();   // 「メニューバーを隠す」（テーマの適用に合わせる）
        FavBar.ItemsSource = App.Favorites.BarItems;
        App.Favorites.BarItems.CollectionChanged += FavBarItems_Changed;
        Closed += (_, _) => App.Favorites.BarItems.CollectionChanged -= FavBarItems_Changed;
        PopupBlockMenu.IsChecked = App.Settings.Data.BlockPopups;
        AdBlockMenu.IsChecked = App.Settings.Data.BlockAds;
        HighlightPaletteMenu.IsChecked = App.Settings.Data.HighlightPalette;
        AnchorAutoScrollMenu.IsChecked = App.Settings.Data.AnchorAutoScroll;
        AnchorTicksMenu.IsChecked = App.Settings.Data.AnchorTicks;
        CopyTabsCleanMenu.IsChecked = App.Settings.Data.CopyTabsClean;
        LoadLastHighlightColor();
        UpdateSearchTip();
        App.Favorites.Items.CollectionChanged += OnFavoritesChanged;
        Closed += (_, _) => App.Favorites.Items.CollectionChanged -= OnFavoritesChanged;
        App.ReadingList.Items.CollectionChanged += OnReadingListChanged;
        Closed += (_, _) => App.ReadingList.Items.CollectionChanged -= OnReadingListChanged;
        _suggestTimer.Tick += (_, _) => { _suggestTimer.Stop(); AsyncHandler.Run(ShowSuggestAsync, "MainWindow.SuggestTimer"); };
        _addrSearchTimer.Tick += (_, _) => { _addrSearchTimer.Stop(); AsyncHandler.Run(ShowAddressSearchRowsAsync, "MainWindow.AddressSearchTimer"); };
        _findTimer.Tick += (_, _) => { _findTimer.Stop(); _ = FindAsync(0); };
        Loaded += (_, _) => AsyncHandler.Run(StartupAsync, "MainWindow.Startup");
        Loaded += (_, _) => ApplyMenuShortcuts();   // ショートカット キーのカスタマイズを、メニューの表示に反映
        // MiniView の「元に戻す」で、タブを戻す先（最後に触ったウィンドウ）を覚える
        _activationOrder.Add(this);
        Activated += (_, _) => { _activationOrder.Remove(this); _activationOrder.Add(this); };
        InitInputHook();   // Alt の単体押し・中ボタン＋ホイール
        PreviewMouseUp += MiddleWheel_MouseUp;
        // 本体のショートカットが以前の形式なら、同じ AppUserModelID を付けて作り直す
        Loaded += (_, _) =>
        {
            try { if (StartMenuShortcut.Exists()) StartMenuShortcut.Create(); }
            catch (Exception ex) { Program.LogIgnored("MainWindow.MainShortcut", ex); }
        };
        Loaded += (_, _) => AsyncHandler.Run(async () => { foreach (var app in WebAppStore.All()) await WebAppInstaller.RepairAsync(app); }, "MainWindow.RepairWebApps");   // 作成済みのアプリのアイコンを直す
        Closed += (_, _) =>
        {
            _windowClosed = true;
            StopAllTimers();   // 閉じたあとも動き続けて、閉じたウィンドウを触らないように
            _activationOrder.Remove(this);
            MiniViewWindow.OnMainWindowClosed(this);
        };
        PreviewKeyUp += (_, ke) => { var k = ke.Key == Key.ImeProcessed ? ke.ImeProcessedKey : ke.Key; if (k == Key.W || k == Key.LeftCtrl || k == Key.RightCtrl) _ctrlWHeld = false; };   // Ctrl+W 長押しの判定用
        // 最小化する前の状態（最大化したまま最小化して閉じたときも、最大化を記憶するため）
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized) _lastShownState = WindowState; };
        Closing += (_, _) => { if (!IsStealth && !IsHiddenHost) SaveWindowBounds(); SaveSession(); };   // 画面に出ない入れ物のウィンドウは、位置もタブも保存しない

        // 読み込みバーを滑らかに動かすタイマー
        // 読み込み中・終わりぎわのタブがあるあいだだけ動かす（何も読み込んでいないときは止まっていて、CPU を起こさない）
        _progressTimer.Tick += (_, _) => TickProgress();
        KickProgress();

        // 使っていないタブを休止する（1分ごとに確認）
        _sleepTimer.Tick += (_, _) => { AutoSuspendTick(); AutoSleepTick(); };
        _sleepTimer.Start();
    }

    /// <summary>このウィンドウのタイマーをすべて止める（ウィンドウが閉じられたとき）</summary>
    private void StopAllTimers()
    {
        foreach (var t in new DispatcherTimer?[] { _fsTimer, _sleepTimer, _progressTimer, _suggestTimer, _addrSearchTimer, _findTimer, _ctrlWPoll, _menuKeyTimer })
        {
            try { t?.Stop(); } catch (Exception ex) { Program.LogIgnored("MainWindow.StopAllTimers", ex); }
        }
    }

    // ───────── タブ管理 ─────────

    internal static Task<CoreWebView2Environment> GetEnvAsync()
    {
        lock (_envGate) return _envTask ??= CreateEnvAsync();
    }

    private static async Task<CoreWebView2Environment> CreateEnvAsync()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NetCompass", "WebView2");
            // 起動時にだけ決められる設定（プロキシ・言語・自動再生・GPU）。変更後は再起動で反映される
            var cfg = App.Settings.Data;
            var args = new List<string>();
            if (!string.IsNullOrWhiteSpace(cfg.ProxyServer) && SettingsData.IsSafeProxy(cfg.ProxyServer.Trim())) args.Add("--proxy-server=" + cfg.ProxyServer.Trim());
            if (App.SafeMode) cfg = new SettingsData { ProxyServer = cfg.ProxyServer, Language = cfg.Language };
            else FontPrefs.Apply(cfg, dir);   // 規定フォント（WebView2 を起動する前に書く）
            if (cfg.DisableGpu) args.Add("--disable-gpu");
            if (cfg.AutoplayPolicy == "UserGesture") args.Add("--autoplay-policy=user-gesture-required");
            else if (cfg.AutoplayPolicy == "Allow") args.Add("--autoplay-policy=no-user-gesture-required");
            if (cfg.BlockWebRtcIp) args.Add("--force-webrtc-ip-handling-policy=disable_non_proxied_udp");
            if (cfg.DisableQuic) args.Add("--disable-quic");
            if (cfg.DisableSmoothScroll) args.Add("--disable-smooth-scrolling");
            if (cfg.NoBackgroundThrottle) args.Add("--disable-background-timer-throttling --disable-renderer-backgrounding");
            if (cfg.DisableMediaKeys) args.Add("--disable-features=HardwareMediaKeyHandling");
            var options = new CoreWebView2EnvironmentOptions();
            if (args.Count > 0) options.AdditionalBrowserArguments = string.Join(" ", args);
            if (!string.IsNullOrWhiteSpace(cfg.Language) && SettingsData.IsSafeLanguage(cfg.Language.Trim())) options.Language = cfg.Language.Trim();
            LoginDiag.RecordStartup(dir);
            var env = await CoreWebView2Environment.CreateAsync(null, dir, options);
            env.BrowserProcessExited += (_, e) =>
            {
                // 異常終了した環境は使い続けず、次に開くときに作り直す
                if (e.BrowserProcessExitKind == CoreWebView2BrowserProcessExitKind.Failed)
                    lock (_envGate) _envTask = null;
            };
            _browserExitNotified = false;   // 作り直した環境が異常終了したときも、もう一度知らせる
            return env;
        }
        catch (Exception ex)
        {
            lock (_envGate) _envTask = null;   // 失敗したときは、次に呼ばれたときに作り直せるようにする
            NotifyEnvFailure(ex);
            throw;
        }
    }

    private static bool _envFailureShown;
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";

    /// <summary>
    /// WebView2 を使う準備ができなかったとき、理由と対処を1回だけ画面で知らせる
    /// （知らせないと、空のタブが残るだけで、何が起きたか分からないため）。
    /// ランタイムが入っていないとき（Windows 10 など）は、配布ページを開くかも尋ねる
    /// </summary>
    private static void NotifyEnvFailure(Exception ex)
    {
        try
        {
            if (_envFailureShown) return;
            _envFailureShown = true;
            var d = Application.Current?.Dispatcher;
            if (d == null || d.HasShutdownStarted) return;
            bool noRuntime = ex is WebView2RuntimeNotFoundException;
            d.BeginInvoke(new Action(() =>
            {
                try
                {
                    var owner = Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsVisible);
                    if (noRuntime)
                    {
                        if (RetroMessage.Show(owner,
                                "NetCompass の表示に必要な「Microsoft Edge WebView2 ランタイム」が見つかりませんでした。\n\n"
                              + "インストールしてから、NetCompass を起動し直してください。\n"
                              + "ダウンロードのページを開きますか？",
                                "WebView2 ランタイムがありません", true))
                            Process.Start(new ProcessStartInfo(WebView2DownloadUrl) { UseShellExecute = true });
                    }
                    else
                    {
                        RetroMessage.Show(owner,
                            "ページを表示する準備ができませんでした。\n\n"
                          + "・NetCompass がほかにも動いていないか、確認してください（タスクマネージャー）。\n"
                          + "・解決しないときは、PC を再起動してから、もう一度お試しください。\n\n"
                          + ex.GetBaseException().Message,
                            "NetCompass");
                    }
                }
                catch (Exception ex2) { Program.LogIgnored("MainWindow.NotifyEnvFailure", ex2); }
            }));
        }
        catch (Exception ex3) { Program.LogIgnored("MainWindow.NotifyEnvFailure", ex3); }
    }

    /// <summary>
    /// WebView2 を準備する。Stealth のときは InPrivate（Cookie・キャッシュ・履歴をディスクに残さない専用のプロファイル）で作る。
    /// 通常のプロファイルとは別名にして、同じ環境の中で両方を同時に使えるようにしている。
    /// すべての Stealth の WebView2 が閉じられると、InPrivate の内容は破棄される
    /// </summary>
    internal static async Task EnsureCoreAsync(Microsoft.Web.WebView2.Wpf.WebView2 wv, bool stealth)
    {
        var env = await GetEnvAsync();
        if (!stealth) await wv.EnsureCoreWebView2Async(env);
        else
        {
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "NetCompassStealth";
            options.IsInPrivateModeEnabled = true;
            await wv.EnsureCoreWebView2Async(env, options);
        }
        PostRequestLog.Attach(wv.CoreWebView2);
        try { await wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(PasskeyHookScript); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.PasskeyHook", ex); }
    }

    /// <summary>
    /// 入力欄の下に出る WebView2 の「保存されたパスキー」の候補（条件付き UI）は出さず、要求を預かる。
    /// 預かった要求は、NetCompass のログイン情報のパネルの「パスキーでログイン」（PasswordScript）から実行して、結果をサイトに返す。
    /// 取り消し・失敗のときは預かったままにするので、もう一度選べる。サイトが取り消したら手放す
    /// </summary>
    private const string PasskeyHookScript = """
        (() => {
            if (!window.PublicKeyCredential || !navigator.credentials || window.__ncPasskey) return;
            const get = navigator.credentials.get.bind(navigator.credentials);
            let pending = null, busy = false;
            navigator.credentials.get = options => {
                if (!options || options.mediation !== 'conditional' || !options.publicKey) return get(options);
                return new Promise((resolve, reject) => {
                    const signal = options.signal;
                    const request = { options, resolve, reject };
                    const abort = () => {
                        if (pending === request) pending = null;
                        reject(signal.reason || new DOMException('Aborted', 'AbortError'));
                    };
                    if (signal && signal.aborted) { abort(); return; }
                    if (signal) signal.addEventListener('abort', abort, { once: true });
                    pending = request;
                });
            };
            Object.defineProperty(window, '__ncPasskey', { value: Object.freeze({
                has: () => pending !== null,
                run: () => {
                    const request = pending;
                    if (!request || busy) return;
                    busy = true;
                    get({ publicKey: request.options.publicKey, signal: request.options.signal }).then(
                        credential => { busy = false; if (pending === request) pending = null; request.resolve(credential); },
                        () => { busy = false; });
                }
            }) });
        })();
        """;

    /// <summary>通常のプロファイルの core（開いているタブのどれか）。無ければ null</summary>
    internal static CoreWebView2? NormalProfileCore()
    {
        foreach (var w in System.Windows.Application.Current?.Windows.OfType<MainWindow>().ToList() ?? new List<MainWindow>())
        {
            if (w.IsStealth) continue;
            foreach (var t in w._tabs.ToList())
                try { if (!t.IsStealth && t.WebView.CoreWebView2 is { } core) return core; }
                catch (Exception ex) { Program.LogIgnored("MainWindow.NormalProfileCore", ex); }   // 破棄済みの WebView2
        }
        return null;
    }

    private static Task? _startupClean;

    /// <summary>「終了時に削除する」に設定された閲覧データを、次の起動時（最初のタブを作った直後）に削除する</summary>
    private static async Task CleanOnStartupAsync(CoreWebView2 core)
    {
        var cfg = App.Settings.Data;
        try
        {
            // 前回の「危険を承知で開く」の許可が WebView2 側に残っていても、引き継がない
            await core.ClearServerCertificateErrorActionsAsync();
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.ClearCertActions", ex); }
        try
        {
            if (cfg.ClearHistoryOnExit) App.History.Clear();
            await WebViewCleanup.ClearPendingAsync(core);   // 前に消しきれなかった WebView2 側のデータもここで消す
            var kinds = (CoreWebView2BrowsingDataKinds)0;
            if (cfg.ClearCookiesOnExit) kinds |= CoreWebView2BrowsingDataKinds.Cookies;
            if (cfg.ClearCacheOnExit) kinds |= CoreWebView2BrowsingDataKinds.DiskCache;
            if (cfg.ClearCookiesOnExit) LoginDiag.Note("「終了時に削除」の設定により、Cookie を削除します");
            if ((int)kinds != 0) await core.Profile.ClearBrowsingDataAsync(kinds);
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.CleanOnStartupAsync", ignoredEx1); }
    }

    /// <summary>同じ名前のファイルがあるときは「名前 (2).拡張子」のようにして重ならない保存先を作る</summary>
    internal static string UniquePath(string path)
    {
        if (!IsTaken(path)) return path;
        string dir = Path.GetDirectoryName(path) ?? "";
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 2; i < 1000; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!IsTaken(candidate)) return candidate;
        }
        return path;
    }

    /// <summary>そのパスが使われているか。ファイルがあるか、ダウンロード中の別の項目が同じ保存先を持っているか
    /// （ダウンロード中はまだファイルができていないことがあり、同じ名前を続けて保存すると重なるため）</summary>
    private static bool IsTaken(string path)
    {
        if (File.Exists(path) || File.Exists(path + ".crdownload") || File.Exists(path + DownloadItem.WorkExt)) return true;
        return UsedByActiveDownload(path);
    }

    private static bool UsedByActiveDownload(string path)
    {
        foreach (var d in App.Downloads)
        {
            // 名前を戻せなかった完成品（作業用の名前のまま）は、消したり上書きしたりしない
            if (string.Equals(d.FilePath, path + DownloadItem.WorkExt, StringComparison.OrdinalIgnoreCase) && File.Exists(d.FilePath)) return true;
            // 進行中（または名前を戻している最中）のものは、完了後の保存先も、作業用ファイルの場所も、使用中として扱う
            if ((d.InProgress || d.IsFinalizing)
                && (string.Equals(d.TargetPath, path, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    /// <summary>メインのタブで URL を開く（ポップアップウィンドウの中から開かれたリンク用）</summary>
    public void OpenInNewTab(string url) => _ = AddTabAsync(url);

    private BrowserTab? _lastBackgroundTab, _backgroundBase;

    /// <summary>表示中のタブはそのままで、裏の新しいタブに URL を開く</summary>
    private void OpenInBackgroundTab(string url) => _ = AddTabAsync(url, background: true);

    /// <summary>
    /// 新しいウィンドウの要求（window.open / target=_blank）の処理。
    /// 以前は e.Handled だけ立てて URL を別タブで開き直していたため、開いた側のページとの
    /// つながり（window.opener / postMessage / window.close）が切れて、ポップアップ型のログインや
    /// 3Dセキュア認証が完了できなかった。ここでは本物の新しいウィンドウ（CoreWebView2）を渡してつなげる。
    /// </summary>
    private void OnNewWindowRequested(BrowserTab from, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (IsPopupBlocked(from.WebView.CoreWebView2?.PageUrl(), e))
        {
            _blockedPopupOrigin = SiteStore.OriginOf(from.WebView.CoreWebView2?.PageUrl());
            StatusText.Text = "ポップアップをブロックしました: " + UrlHelper.ToDisplay(e.Uri);
            return;
        }

        // 大きさや位置の指定があるものは「ポップアップ型」（ログイン・本人認証など）。小さなウィンドウで開く
        bool popupStyle = e.WindowFeatures.HasSize || e.WindowFeatures.HasPosition;
        var deferral = e.GetDeferral();
        _ = OpenNewWindowAsync(from, e, deferral, popupStyle);
    }

    /// <summary>新しいウィンドウの要求をブロックするか（タブ・小窓・サイトアプリで共通）。
    /// ユーザー操作でない要求が対象。サイトごとの設定が先、無ければ環境設定に従う。認証の画面は通す</summary>
    internal static bool IsPopupBlocked(string? pageUrl, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (e.IsUserInitiated || AuthFlow.IsKnownAuthUrl(e.Uri)) return false;
        bool? site = SiteStore.PopupsAllowed(SiteStore.OriginOf(pageUrl));
        return site.HasValue ? !site.Value : App.Settings.Data.BlockPopups;
    }

    private async Task OpenNewWindowAsync(BrowserTab from, CoreWebView2NewWindowRequestedEventArgs e,
                                          CoreWebView2Deferral deferral, bool popupStyle)
    {
        PopupWindow? win = null;
        BrowserTab? added = null;
        try
        {
            if (popupStyle)
            {
                // 認証ポップアップは、Google などが拒む古いユーザーエージェントではなく標準のものを使う
                string ua = from.DefaultUserAgent;
                if (string.IsNullOrEmpty(ua)) ua = from.WebView.CoreWebView2.Settings.UserAgent;
                win = new PopupWindow(this);
                await win.AttachAsync(e, ua);
            }
            else
            {
                var before = _tabs.ToHashSet();
                var adding = AddTabAsync("", e, parent: from);
                added = _tabs.FirstOrDefault(t => !before.Contains(t));   // タブは最初の await より前に一覧へ入る
                await adding;
            }
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.OpenNewWindowAsync", ex);
            // 開けなかったときは何も開かず、作りかけのタブ・ウィンドウを片付ける
            try { e.NewWindow = null; } catch (Exception ex2) { Program.LogIgnored("MainWindow.OpenNewWindowAsync", ex2); }
            try
            {
                win?.Close();
                if (added != null && _tabs.Contains(added)) CloseTab(added);
            }
            catch (Exception ex3) { Program.LogIgnored("MainWindow.OpenNewWindowAsync", ex3); }
        }
        finally
        {
            deferral.Complete();
        }
    }

    // いまの文書の種類：blank=中身なし / error=標準のエラー・警告画面 / page=普通のページ
    private const string ErrorDocumentJs =
        "(function(){var b=document.body;if(!b||(!b.childElementCount&&!b.textContent.trim()))return 'blank';return location.protocol==='chrome-error:'?'error':'page';})()";

    /// <summary>
    /// ダウンロードが始まると、元のページへの移動は「中断」（ConnectionAborted など）として通知される。
    /// それを本物のエラーとして扱うとページが消えてしまうので、少し待ってダウンロードが始まっていたらエラー画面を出さない。
    /// </summary>
    private async Task ShowErrorUnlessDownloadAsync(BrowserTab tab, CoreWebView2 core, string? failed,
                                                    CoreWebView2WebErrorStatus status, DateTime navStart)
    {
        bool abortLike = status is CoreWebView2WebErrorStatus.ConnectionAborted
            or CoreWebView2WebErrorStatus.ConnectionReset
            or CoreWebView2WebErrorStatus.Disconnected
            or CoreWebView2WebErrorStatus.Unknown;
        try
        {
            if (abortLike)
            {
                // 待つのは、ダウンロードや外部アプリの起動で「中断」になりうるときだけ
                if (status is CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.Unknown
                    && tab.LastNetError.Code is null or "" or "net::ERR_ABORTED")   // 原因がはっきりしていれば待たない
                    await Task.Delay(800);
                if (tab.LastDownloadStarted >= navStart.AddSeconds(-1)) return;   // ダウンロードのための移動だった
                if (tab.IsLoading || tab.ErrorUrl != null) return;               // すでに別のページへ移動した
                if (tab.LastExternalLaunch >= navStart.AddSeconds(-1)) return;   // 外部アプリを開く移動だった

                // 中断された移動（外部アプリの起動・ポップアップ・ログイン完了後の移動など）では、
                // 元のページがそのまま表示され続ける。本当にエラー画面が出ているときだけ置き換える。
                try
                {
                    if (await core.ExecuteScriptAsync(ErrorDocumentJs) == "\"page\"") return;
                }
                catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.ShowErrorUnlessDownloadAsync", ignoredEx2); return; }   // 調べられないときは、ページを消さない
            }
            if (string.IsNullOrEmpty(failed) || failed.StartsWith("data:")) return;

            // 「安全な接続はサポートされていません」「証明書に問題があります」のような警告画面は、
            // 利用者が「サイトに進む」「戻る」を選ぶための画面。ここで独自エラー画面に置き換えると
            // 選ぶ前に消えてしまうので、警告画面が出ているあいだは何もしない。
            // 中身の無いページ（標準のエラー画面を止めたとき）には警告画面も無いので、待たずに置き換える
            string kind = await core.ExecuteScriptAsync(ErrorDocumentJs);
            if (tab.IsLoading || tab.ErrorUrl != null) return;
            // http:// で原因が「不明」のまま画面に中身があれば、「サイトに進む／戻る」の警告画面なので残す
            if (kind != "\"blank\"" && status == CoreWebView2WebErrorStatus.Unknown
                && failed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return;
            if (kind != "\"blank\"" && await IsInterstitialShownAsync(tab, core)) return;

            tab.ErrorUrl = failed;
            tab.NavigatingToError = true;
            core.NavigateToString(ErrorPage.Build(failed, status, App.Settings.Data.HomeUrl, tab.LastNetError.Code, InternalKey));
        }
        catch (Exception ignoredEx3) { Program.LogIgnored("MainWindow.ShowErrorUnlessDownloadAsync", ignoredEx3); }
    }

    /// <summary>
    /// ブラウザー標準の警告画面（HTTPS でないサイト・証明書エラー・セーフブラウジングなど）が
    /// 表示されているかを調べる。利用者が「サイトに進む」を選べる画面なので、置き換えてはいけない
    /// </summary>
    private async Task<bool> IsInterstitialShownAsync(BrowserTab tab, CoreWebView2 core)
    {
        const string js = @"(function(){try{
if(location.protocol!=='chrome-error:')return false;
if(document.querySelector('#proceed-link,#proceed-button,#primary-button'))return true;
var c=(document.body&&document.body.className||'')+' '+(document.documentElement.className||'');
return /(^|\s)(ssl|safe-browsing|https-only|captive-portal|bad-clock)/i.test(c);
}catch(e){return false;}})()";
        try
        {
            // 警告画面の中身ができあがるまで、少しだけ待つ（2回まで確認）
            for (int i = 0; i < 2; i++)
            {
                await Task.Delay(i == 0 ? 250 : 400);
                if (tab.IsLoading || tab.ErrorUrl != null) return true;   // すでに別のページへ移動した
                string r = await core.ExecuteScriptAsync(js);
                if (r == "true") return true;
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.IsInterstitialShownAsync", ex); }
        return false;
    }

    /// <summary>
    /// 閉じたタブの WebView2 を片付ける。このタブで始めたダウンロードが進行中のときは、破棄しない。
    /// 破棄するとダウンロードの進捗・完了の通知が途切れ、ダウンロード画面が「0 B」のまま止まって見えるため
    /// （実際にはダウンロードは終わっている）。画面からは外して隠し、ダウンロードが終わってから破棄する
    /// </summary>
    private void DisposeTabWebView(BrowserTab tab)
    {
        var wv = tab.WebView;
        if (HasActiveDownload(tab))
        {
            try { wv.Visibility = Visibility.Collapsed; } catch (Exception ignoredEx5a) { Program.LogIgnored("MainWindow.DisposeTabWebView", ignoredEx5a); }
            Park(tab, wv);
            return;
        }
        try { ContentHost.Children.Remove(wv); } catch (Exception ignoredEx5b) { Program.LogIgnored("MainWindow.DisposeTabWebView", ignoredEx5b); }
        wv.Dispose();
    }

    // ダウンロードが終わるまで、このウィンドウに隠して預かっている WebView2（閉じたタブ・MiniView・閉じたウィンドウの分）
    private readonly List<(BrowserTab Tab, Microsoft.Web.WebView2.Wpf.WebView2 View)> _parked = new();

    /// <summary>
    /// 閉じた MiniView のタブの WebView2 を片付ける。このタブで始めたダウンロードが進行中のときは、破棄せず、
    /// いま開いているウィンドウに隠して預け、ダウンロードが終わってから破棄する（タブを閉じるときと同じ。破棄するとダウンロードが途切れる）。
    /// 呼ぶ前に、MiniView の画面から WebView2 を外しておくこと
    /// </summary>
    internal static void DisposeMiniWebView(BrowserTab tab)
    {
        var wv = tab.WebView;
        try
        {
            if (Application.Current is { } app && !app.Dispatcher.HasShutdownStarted && HasActiveDownload(tab))
            {
                var host = app.Windows.OfType<MainWindow>().FirstOrDefault(x => x.IsLoaded && x.IsStealth == tab.IsStealth);
                if (host != null) { host.Park(tab, wv); return; }
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.DisposeMiniWebView", ex); }
        try { wv.Dispose(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DisposeMiniWebView", ex); }
    }

    /// <summary>WebView2 をこのウィンドウに隠して預かる。startWatch=false は、ほかのウィンドウからの引っ越し（終了待ちはもう動いている）</summary>
    private void Park(BrowserTab tab, Microsoft.Web.WebView2.Wpf.WebView2 wv, bool startWatch = true)
    {
        try
        {
            if (wv.Parent is System.Windows.Controls.Panel old && !ReferenceEquals(old, ContentHost)) old.Children.Remove(wv);
            if (!ContentHost.Children.Contains(wv)) ContentHost.Children.Add(wv);
            wv.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.Park", ex);
            try { wv.Dispose(); } catch (Exception ex2) { Program.LogIgnored("MainWindow.Park", ex2); }
            return;
        }
        SilenceHiddenCore(wv.CoreWebView2);   // 隠して残している間、音や動画が鳴り続けないようにする
        _parked.Add((tab, wv));
        if (startWatch) _ = DisposeWhenDownloadsDoneAsync(tab, wv);
    }

    /// <summary>
    /// このウィンドウが閉じる直前に呼ぶ（閉じてよいと決まったあと。App.OnWindowClosing）。
    /// ダウンロード中（開始の準備中を含む）の WebView2 は、ウィンドウと一緒に破棄されないよう、画面に出ない入れ物へ移す
    /// </summary>
    internal void ParkDownloadsBeforeClose()
    {
        if (App.IsExiting) return;
        // 最後の Stealth ウィンドウを閉じるときは、Stealth のダウンロードを中止する決まり（OnStealthWindowClosed）
        if (IsStealth && !Application.Current.Windows.OfType<MainWindow>().Any(w => w != this && w.IsStealth)) return;

        // ポップアップは持ち主と一緒に閉じてしまうので、切り離してから閉じる（ダウンロード中なら隠れて残る）
        foreach (var popup in OwnedWindows.OfType<PopupWindow>().ToList())
            if (popup.HasDownloadToKeep) { popup.Owner = null; popup.Close(); }

        var keep = _tabs.Select(t => (Tab: t, View: t.WebView)).Concat(_parked).Where(x => NeedsKeeping(x.Tab)).ToList();
        if (keep.Count == 0) return;
        var host = GetHiddenHost();
        if (ReferenceEquals(host, this)) return;
        foreach (var (tab, view) in keep)
        {
            bool moving = _parked.RemoveAll(p => ReferenceEquals(p.View, view)) > 0;
            host.Park(tab, view, startWatch: !moving);
        }
    }

    /// <summary>ダウンロードが終わるまで隠して残す WebView2 を、無音にして、動画・音声を止める</summary>
    internal static void SilenceHiddenCore(CoreWebView2? core)
    {
        if (core == null) return;
        try { core.IsMuted = true; } catch (Exception ex) { Program.LogIgnored("MainWindow.SilenceHiddenCore", ex); }
        try { _ = core.ExecuteScriptAsync("try{document.querySelectorAll('video,audio').forEach(function(m){m.pause();});}catch(e){}"); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.SilenceHiddenCore", ex); }
    }

    internal bool HasParkedWebViews => _parked.Count > 0;

    /// <summary>ダウンロードを続けるためだけに残っている、画面に出ない入れ物のウィンドウか</summary>
    internal bool IsDownloadKeeperOnly => IsHiddenHost && _tabs.Count == 0 && _parked.Count > 0;

    /// <summary>この MiniView のタブを閉じたとき、ダウンロードのためにどこかのウィンドウが預かるか（DisposeMiniWebView と同じ条件）</summary>
    internal static bool WillParkMiniTab(BrowserTab tab)
        => HasActiveDownload(tab) && Application.Current.Windows.OfType<MainWindow>().Any(x => x.IsLoaded && x.IsStealth == tab.IsStealth);

    // 高速ダウンロードは OwnerTab を持たないが、Cookie を取り直すためにタブの WebView2 が要るので StartedFrom も見る
    private static bool IsDownloadOf(DownloadItem d, BrowserTab tab)
        => d.InProgress && (ReferenceEquals(d.OwnerTab, tab) || (d is FastDownloadItem && ReferenceEquals(d.StartedFrom, tab)));

    /// <summary>このタブの WebView2 を残す必要があるか（ダウンロード中、または開始の準備中）</summary>
    internal static bool HasActiveDownload(BrowserTab tab)
        => tab.StartingDownloads > 0 || App.Downloads.Any(d => IsDownloadOf(d, tab));

    /// <summary>HasActiveDownload のうち、「中止して終了」と答えたものを除いたもの</summary>
    internal static bool NeedsKeeping(BrowserTab tab)
        => tab.StartingDownloads > 0 || App.Downloads.Any(d => IsDownloadOf(d, tab) && !App.IsAbortAccepted(d));

    private static async Task DisposeWhenDownloadsDoneAsync(BrowserTab tab, Microsoft.Web.WebView2.Wpf.WebView2 wv)
    {
        try
        {
            var limit = DateTime.UtcNow.AddHours(12);   // 止まったままのダウンロードで、いつまでも残さない
            while (HasActiveDownload(tab) && DateTime.UtcNow < limit)
                await Task.Delay(1000);
        }
        catch (Exception ignoredEx5c) { Program.LogIgnored("MainWindow.DisposeWhenDownloadsDoneAsync", ignoredEx5c); }
        try
        {
            // 預かり中にウィンドウを引っ越すことがあるので、いまの親から外す
            if (wv.Parent is System.Windows.Controls.Panel panel) panel.Children.Remove(wv);
            wv.Dispose();
        }
        catch (Exception ignoredEx5d) { Program.LogIgnored("MainWindow.DisposeWhenDownloadsDoneAsync", ignoredEx5d); }
        foreach (var w in Application.Current?.Windows.OfType<MainWindow>().ToList() ?? new List<MainWindow>())
            if (w._parked.RemoveAll(p => ReferenceEquals(p.View, wv)) > 0 && w.IsHiddenHost) CloseHiddenHostIfIdle();   // 預かりが終わって、入れ物が空なら閉じる
    }

    /// <summary>ダウンロードのためだけに開かれた空のタブを閉じる</summary>
    private async Task CloseDownloadHelperTabAsync(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            await Task.Delay(800);
            if (!_tabs.Contains(tab) || _tabs.Count <= 1) return;
            var src = core.PageUrl();
            if (string.IsNullOrEmpty(src) || src == "about:blank" || tab.ErrorUrl != null)
            {
                tab.IsProtected = false;
                CloseTab(tab);
            }
        }
        catch (Exception ignoredEx4) { Program.LogIgnored("MainWindow.CloseDownloadHelperTabAsync", ignoredEx4); }
    }

    private async Task AddTabAsync(string url, CoreWebView2NewWindowRequestedEventArgs? opener = null, bool readerOnLoad = false, TabGroup? group = null, ClosedTab? restore = null, BrowserTab? parent = null, bool background = false, bool closeAfterDownload = false)
    {
        var wv = new Microsoft.Web.WebView2.Wpf.WebView2 { Visibility = Visibility.Collapsed };
        ContentHost.Children.Add(wv);

        var tab = new BrowserTab(wv) { IsStealth = IsStealth, ReaderOnLoad = readerOnLoad, CloseAfterDownload = closeAfterDownload };
        if (restore != null)
        {
            tab.Key = restore.Key;
            tab.OpenerKey = restore.Opener;
            tab.SavedBackHistory = restore.History;
        }
        else tab.OpenerKey = (parent ?? (opener != null ? _current : null))?.Key;
        {
            // ページのリンクから開いたタブ、または指定グループがあるタブは、そのグループに入れる
            var targetGroup = !IsStealth ? (group ?? (opener != null && _current is { IsPinned: false, Group: { } og } ? og : null)) : null;
            // 新しいタブの位置（前回のタブの復元中は、順番どおり末尾に足す）
            int at = App.Settings.Data.NewTabPosition == "Next" && !_restoring && _current != null
                ? _tabs.IndexOf(_current) + 1 : _tabs.Count;
            if (!_restoring) at = Math.Max(at, PinnedCount);   // ピン留めしたタブより左には入れない
            // 裏で続けて開いたときは、開いた順に右へ並べる（「現在のタブの右」の設定で、逆順にならないように）
            if (background && _backgroundBase == _current && _lastBackgroundTab != null)
                at = Math.Max(at, _tabs.IndexOf(_lastBackgroundTab) + 1);
            if (restore != null)
            {
                InsertRestoredTab(tab, restore);
            }
            else if (targetGroup != null)
            {
                targetGroup.Collapsed = false;
                int last = -1;
                for (int i = 0; i < _tabs.Count; i++) if (_tabs[i].Group == targetGroup) last = i;
                if (last >= 0) at = last + 1;
                tab.Group = targetGroup;
            }
            else if (!_restoring && at > 0 && at < _tabs.Count && _tabs[at - 1].Group != null && _tabs[at - 1].Group == _tabs[at].Group)
            {
                // グループの途中に無所属のタブを割り込ませない（グループの右隣へ）
                var splitGroup = _tabs[at - 1].Group;
                while (at < _tabs.Count && _tabs[at].Group == splitGroup) at++;
            }
            if (restore == null) _tabs.Insert(Math.Clamp(at, 0, _tabs.Count), tab);
            if (tab.Group != null) RefreshGroups();
        }
        if (background)
        {
            _lastBackgroundTab = tab;
            _backgroundBase = _current;
            tab.LastActive = DateTime.UtcNow;
            wv.Visibility = Visibility.Hidden;   // 表示中のタブは切り替えずに、裏で準備して読み込む
            try { await InitTabAsync(tab, url, opener); }
            finally
            {
                if (_tabs.Contains(tab))
                {
                    tab.WebView.Visibility = ShouldShow(tab) ? Visibility.Visible : Visibility.Collapsed;
                    UpdateTabResourceState();
                    SaveSession();
                }
            }
            return;
        }
        Select(tab);
        await InitTabAsync(tab, url, opener);
    }

    /// <summary>元の位置へ戻すときに入る番号（戻す処理と、MiniView が飛んでいく先の両方で使う）</summary>
    private int RestoreIndex(ClosedTab closed)
    {
        int IndexOfKey(object? key)
        {
            for (int i = 0; i < _tabs.Count; i++) if (_tabs[i].Key == key) return i;
            return -1;
        }
        int left = IndexOfKey(closed.Left), right = IndexOfKey(closed.Right);
        int at = left >= 0 ? left + 1 : right >= 0 ? right : closed.Index;
        at = Math.Clamp(at, PinnedCount, _tabs.Count);   // ピン留めしたタブより左には入れない

        var group = IsStealth ? null : closed.Group;
        if (group != null)
        {
            // 同じグループのタブが残っていれば、その並びの中（または両端）に戻す
            int first = -1, last = -1;
            for (int i = 0; i < _tabs.Count; i++)
                if (_tabs[i].Group == group) { if (first < 0) first = i; last = i; }
            if (first >= 0) at = Math.Clamp(at, first, last + 1);
        }
        // ほかのグループの途中には割り込ませない（そのグループの右隣へ）
        if (at > 0 && at < _tabs.Count && _tabs[at - 1].Group is { } split && split != group && _tabs[at].Group == split)
            while (at < _tabs.Count && _tabs[at].Group == split) at++;
        return at;
    }

    /// <summary>閉じたタブを元の位置へ入れる。左隣の右 → 右隣の左 → 元の番号、の順で場所を決める</summary>
    private void InsertRestoredTab(BrowserTab tab, ClosedTab closed)
    {
        var group = IsStealth ? null : closed.Group;
        if (group != null)
        {
            group.Collapsed = false;
            tab.Group = group;
        }
        _tabs.Insert(RestoreIndex(closed), tab);
    }

    /// <summary>
    /// タブの WebView2 を準備して、イベントをつなぎ、ページを開く（新しいタブと、休止からの再開で共通）。
    /// 準備中は休止されないよう Initializing を立てる
    /// </summary>
    private async Task InitTabAsync(BrowserTab tab, string url, CoreWebView2NewWindowRequestedEventArgs? opener)
    {
        tab.Initializing = true;
        try { await InitTabCoreAsync(tab, url, opener); }
        finally { tab.Initializing = false; }
    }

    private async Task InitTabCoreAsync(BrowserTab tab, string url, CoreWebView2NewWindowRequestedEventArgs? opener)
    {
        var wv = tab.WebView;
        await EnsureCoreAsync(wv, IsStealth);
        var core = wv.CoreWebView2;
        // 「終了時に削除する」は通常のプロファイルが対象（Stealth のプロファイルでは行わない）
        if (!IsStealth) _startupClean ??= CleanOnStartupAsync(core);
        if (_startupClean != null) await _startupClean;
        if (!IsStealth) await WebViewCleanup.ClearPendingAsync(core);   // Stealth からの削除など、あとで消すことにしたもの
        if (!IsStealth) _ = AskClearEdgePasswordsAsync(core);   // Edge 側のパスワード候補が NetCompass の選択パネルと重なる件（1回だけ確認）
        // 休止から再開したときは、休止する前の拡大率に戻す
        double zoom = tab.SavedZoom > 0 ? tab.SavedZoom : App.Settings.Data.DefaultZoom / 100.0;
        // 休止中にサイトの拡大率が変わっていたら（管理画面や別のタブでの変更）、最新のサイトの設定に合わせる。Stealth は記憶していないので休止前の値のまま
        if (tab.SavedZoom > 0 && !IsStealth && tab.ZoomOrigin.Length > 0)
            zoom = SiteStore.GetZoom(tab.ZoomOrigin) ?? App.Settings.Data.DefaultZoom / 100.0;
        tab.SavedZoom = 0;
        SetZoomQuiet(tab, zoom);

        tab.DefaultUserAgent = core.Settings.UserAgent;
        ApplyUserAgent(tab);
        AdBlock.Attach(core, () => tab.MainNavUri, () => tab.BlockedCount++);
        tab.HostWindow = this;
        _ = HookZoomKeysAsync(core);   // Ctrl+^ / Ctrl+± / Ctrl+0 をページにフォーカスがあるときも受ける
        _ = HookAnchorContextAsync(core);   // 右クリックした要素を、ページ側で控える（「ここにアンカーを打つ」を、右クリックした位置に打つため）
        _ = HookNavLockAsync(core);   // ナビゲーションロック（ロックしていないタブでは何もしない）
        WireCore(tab, core, wv);
        if (tab == _current) UpdateZoomText();
        await tab.PasswordHook;   // パスワード用スクリプトの登録が済んでから、最初のページを開く
        if (!_tabs.Contains(tab)) return;   // 待っている間にタブが閉じられた

        if (opener != null)
        {
            // window.open() で開かれたタブ：ナビゲーションは WebView2 側が行うので、こちらでは移動しない
            tab.OpenedByScript = true;
            opener.NewWindow = core;
            opener.Handled = true;
            return;
        }

        if (url == StealthPage.Marker)
        {
            tab.ShowingStealthStart = true;
            core.NavigateToString(StealthPage.Html);
            return;
        }

        if (InternalName(url) != null) { ShowInternal(tab, core, url); return; }

        if (PortalPage.IsPortal(url))
        {
            ShowPortal(tab, core);
            return;
        }

        var target = UrlHelper.Normalize(url, App.Settings.SearchTemplate);
        core.Navigate(string.IsNullOrEmpty(target) ? "about:blank" : target);
    }

    /// <summary>WebView2 のイベントを、このウィンドウにつなぐ（MiniView から戻ってきたタブも、移った先のウィンドウでつなぎ直す）。
    /// 各処理は、タブがいまこのウィンドウのものであるときだけ動く</summary>
    /// <summary>リンク先の表示は、NetCompass のステータスバーが出ている間はそちらだけにする
    /// （隠しているときや全画面では、WebView2 標準の左下の表示を使う）</summary>
    private void SyncWebStatusBar(BrowserTab tab)
    {
        try
        {
            // 「必要な時だけ」は独自の表示を使う。全画面中は、どの設定でも WebView2 標準の表示
            if (tab.WebView.CoreWebView2 is { } core) core.Settings.IsStatusBarEnabled = !StatusBarBorder.IsVisible
                && !(StatusBarMode == "Auto" && WindowStyle != WindowStyle.None);
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.SyncWebStatusBar", ex); }
    }

    /// <summary>ステータスバーのお知らせは、数秒たったら「完了」に戻す。
    /// 進行中の表示（「...」を含むもの）と、リンクにマウスを乗せている間の表示は残す</summary>
    private void InitStatusReset()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var text = StatusText.Text;
            if (text == "完了" || text.Contains("...") || text.Contains('…') || text.Contains("している最中")) return;
            try { if (_current?.WebView.CoreWebView2?.StatusBarText == text) return; }
            catch (Exception ex) { Program.LogIgnored("MainWindow.InitStatusReset", ex); }
            StatusText.Text = _current?.IsLoading == true ? "読み込み中..." : "完了";
        };
        var property = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        EventHandler changed = (_, _) => { timer.Stop(); timer.Start(); ShowNoticeIfImportant(StatusText.Text); };
        property.AddValueChanged(StatusText, changed);
        Closed += (_, _) => { timer.Stop(); property.RemoveValueChanged(StatusText, changed); };
        InitStatusBarMode();
    }

    private void WireCore(BrowserTab tab, CoreWebView2 core, Microsoft.Web.WebView2.Wpf.WebView2 wv)
    {
        PdfViewerHost.Attach(core, () => ShowPrintDialog(core), () => wv.ZoomFactor, () => { if (tab == _current) OpenFind(); });
        WebViewUi.AttachDialogs(wv);
        // このタブのイベント処理は、最後に WireCore したものだけが有効（A→MiniView→B→MiniView→A と経由しても、A 用の処理が二重にならない）
        var token = new object();
        tab.WireToken = token;
        // 前のウィンドウの処理は外す（残ると、閉じたウィンドウがメモリから解放されない）
        foreach (var unwire in tab.Unwire)
        {
            try { unwire(); }
            catch (Exception ex) { Program.LogIgnored("MainWindow.Unwire", ex); }   // 閉じた iframe など
        }
        tab.Unwire.Clear();
        SyncWebStatusBar(tab);
        // 閉じたあと開き直したタブで辿れるように、「戻る」側の履歴を控えておく
        {
            EventHandler<object> onEvent = (_, _) => AsyncHandler.Run(async () =>
        {
            if (tab.HostWindow != this || tab.WireToken != token || IsStealth || !App.Settings.Data.SaveHistory) return;
            var back = await CaptureBackHistoryAsync(core);
            if (back != null && tab.WireToken == token) tab.LiveBackHistory = back;
        }, "MainWindow.HistoryChanged");
            core.HistoryChanged += onEvent;
            tab.Unwire.Add(() => core.HistoryChanged -= onEvent);
        }
        {
            EventHandler<CoreWebView2PermissionRequestedEventArgs> onEvent = (_, e) => { if (tab.HostWindow != this || tab.WireToken != token || !_tabs.Contains(tab)) return; OnPermissionRequested(e, null); };
            core.PermissionRequested += onEvent;
            tab.Unwire.Add(() => core.PermissionRequested -= onEvent);
        }

        {
            EventHandler<CoreWebView2DownloadStartingEventArgs> onEvent = (_, e) =>
        {
            // タブがすでに一覧から外れていても（ダウンロード中なので破棄を待っているタブ）、必ずここで受け持つ。
            // 受け持たないと Handled にならず、標準（Edge と同じ）のダウンロード表示が出てしまう
            if (tab.HostWindow != this || tab.WireToken != token) return;
            if (tab.InMiniView) return;   // MiniView の表示中は、MiniView 側が受け持つ（保存先の確認などの親ウィンドウが MiniView になる）
            OnDownloadStarting(tab, core, e, null);
        };
            core.DownloadStarting += onEvent;
            tab.Unwire.Add(() => core.DownloadStarting -= onEvent);
        }

        // 「外部のアプリを開きますか？」の確認が出る移動は、読み込みの中断として通知されるので、エラー扱いにしない
        // 「選択して要素を非表示」からの通知（隠した/元に戻したセレクターの保存、モード終了）
        void OnHideMessage(string json, string source)
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try
            {
                if (tab.ShowingPortal || tab.WebView.CoreWebView2 != core) return;
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                var t = root.GetProperty("t").GetString();
                if (t == "end") { tab.HidePicking = false; if (_hideTab == tab) _hideTab = null; return; }
                if ((t != "hide" && t != "unhide") || IsStealth) return;
                if (!tab.HidePicking) return;   // 利用者が選択モードを始めたタブの通知だけ受け付ける（ページが勝手にルールを増減できないように）
                var host = HideHost(source);
                if (host == null || host != HideHost(core.PageUrl())) return;
                var sel = root.GetProperty("sel").GetString() ?? "";
                if (t == "hide") HideStore.Add(host, sel);
                else { HideStore.Remove(host, sel); ApplyHideRules(core, true); }
            }
            catch (Exception ignoredEx5) { Program.LogIgnored("MainWindow.WireCore", ignoredEx5); }
        }

        {   // 別のページに移ったら、選択モードは終わり
            EventHandler<CoreWebView2ContentLoadingEventArgs> onEvent = (_, _) => { if (tab.HostWindow == this && tab.WireToken == token) tab.HidePicking = false; };
            core.ContentLoading += onEvent;
            tab.Unwire.Add(() => core.ContentLoading -= onEvent);
        }

        // 「ウォッチ」の場所選びからの通知（選んだ／やめた）
        void OnWatchPickMessage(string json, string source)
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try
            {
                if (tab.ShowingPortal || tab.WebView.CoreWebView2 != core || IsStealth) return;
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                OnWatchMessage(tab, core, source, doc.RootElement);
            }
            catch (Exception ignoredExW1) { Program.LogIgnored("MainWindow.WireCore", ignoredExW1); }
        }

        // 「ページに貼るメモ」からの通知（メモ一覧の保存、メモの右クリック）
        void OnMemoMessage(string json, string source)
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try
            {
                if (tab.ShowingPortal || tab.WebView.CoreWebView2 != core || IsStealth) return;
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("t", out var tp)) return;
                var t = tp.GetString();
                if (t != "memoSave" && t != "memoMenu") return;
                var key = root.GetProperty("key").GetString();
                // ページが送ってきたキーは、そのページ自身のサイトのものだけ受け付ける
                if (key == null || MemoStore.PageKey(key) != key || MemoStore.HostOf(key) != HideHost(source)) return;
                if (t == "memoSave") { MemoStore.Set(key, root.GetProperty("memos")); RememberPageTitle(tab, core); }
                else ShowMemoMenu(tab, core, root);
            }
            catch (Exception ignoredEx6) { Program.LogIgnored("MainWindow.WireCore", ignoredEx6); }
        }

        // 「ページ内ハイライト」からの通知（そのページのハイライト一覧の保存）
        void OnHighlightMessage(string json, string source, bool isolated)
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try
            {
                if (tab.WebView.CoreWebView2 != core) return;
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("t", out var tp)) return;
                // 拡大・縮小のキーは、ポータルでも Stealth でも受ける（ページ側で標準のズームを止めているので、ここで受けないと何も起きなくなる）
                if (!isolated && tp.GetString() == "zoomKey")
                {
                    if (_current == tab && SameOriginSource(source, core.PageUrl()) && root.TryGetProperty("d", out var zdp) && zdp.ValueKind == System.Text.Json.JsonValueKind.Number) ZoomKey(zdp.GetInt32(), true);
                    return;
                }
                if (tab.ShowingPortal || IsStealth) return;
                if (!isolated)   // ページ側（通常の実行環境）から受けるのはアンカーの状態だけ。保存・操作の通知は隔離側からのみ
                {
                    if (tp.GetString() == "anchorState") AnchorStateFromPage(source, root);
                    return;
                }
                if (tp.GetString() == "hlColor")
                {
                    var lc = root.TryGetProperty("color", out var lcp) && lcp.ValueKind == System.Text.Json.JsonValueKind.String ? lcp.GetString() : null;
                    if (lc != null && HighlightStore.Colors.Any(c => c.Key == lc)) RememberHighlightColor(lc);
                    return;
                }
                if (tp.GetString() == "hlKey") { if (_current == tab) HighlightShortcut(); return; }   // ページ内で押された Alt+H
                if (tp.GetString() != "hlSave") return;
                var key = root.GetProperty("key").GetString();
                // ページが送ってきたキーは、そのページ自身のサイトのものだけ受け付ける（メモと同じ）
                if (key == null || MemoStore.PageKey(key) != key || MemoStore.HostOf(key) != HideHost(source)) return;
                HighlightStore.Set(key, root.GetProperty("items"));
                RememberPageTitle(tab, core);
            }
            catch (Exception ignoredEx7) { Program.LogIgnored("MainWindow.WireCore", ignoredEx7); }
        }

        // リーダーモードからの通知（表示の切り替え、その場で変えた見た目の保存、常にリーダーモードにするサイト）
        void OnReaderMessage(string json, string source)
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try
            {
                if (tab.ShowingPortal || tab.WebView.CoreWebView2 != core) return;
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("t", out var tp)) return;
                var t = tp.GetString();
                if (t == "readerState")
                {
                    // ReaderOn はページの申告では立てない（NetCompass 側でリーダーを注入した時点で立てる: MainWindow.Reader.cs）。
                    // ページから受け付けるのは「閉じた」という通知だけ
                    if (root.TryGetProperty("on", out var onp) && onp.ValueKind == System.Text.Json.JsonValueKind.False && tab.ReaderOn)
                    {
                        tab.ReaderOn = false;
                        if (tab == _current) UpdateReaderBtn();
                    }
                    return;
                }
                if (!tab.ReaderOn) return;   // 以下は、リーダーモードを表示しているときだけ受け付ける
                if (t == "readerPrefs")
                {
                    ReaderScript.ReadPrefs(App.Settings.Data, root.GetProperty("prefs"));
                    App.Settings.Save();
                }
                else if (t == "readerAuto" && !IsStealth)
                {
                    var host = HideHost(source);
                    if (host == null || host != HideHost(core.PageUrl())) return;
                    var list = App.Settings.Data.ReaderAutoHosts;
                    list.RemoveAll(h => h == host);
                    if (root.GetProperty("on").GetBoolean()) list.Add(host);
                    App.Settings.Save();
                }
                else if (t == "readerSettings")
                    Dispatcher.BeginInvoke(new Action(() => Settings_Click(this, new RoutedEventArgs())));
                // 「あとで読む」：ページが送ってきた内容（URL・タイトル）は使わず、いま表示しているページ自身の情報だけを登録する
                else if (t == "readLater")
                    Dispatcher.BeginInvoke(new Action(() => ToggleReadLaterFromReader(tab, core)));
                else if (t == "readLaterList")
                    Dispatcher.BeginInvoke(new Action(() => ReadingList_Click(this, new RoutedEventArgs())));
            }
            catch (Exception ignoredEx8) { Program.LogIgnored("MainWindow.WireCore", ignoredEx8); }
        }

        {   // ズームのキー・アンカー
            EventHandler<CoreWebView2WebMessageReceivedEventArgs> onEvent = (_, e) => OnHighlightMessage(e.WebMessageAsJson, e.Source, false);
            core.WebMessageReceived += onEvent;
            tab.Unwire.Add(() => core.WebMessageReceived -= onEvent);
        }
        // メモ・ハイライト・リーダーモード・要素の非表示とウォッチの場所選びは、ページのスクリプトが触れない隔離環境で動かし、通知もそこからだけ受ける
        IsoWorld.Init(core, json =>
        {
            string source;
            try
            {
                using var d = System.Text.Json.JsonDocument.Parse(json);
                source = d.RootElement.GetProperty("src").GetString() ?? "";
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.IsoMessage", ex); return; }
            OnMemoMessage(json, source);
            OnHighlightMessage(json, source, true);
            OnReaderMessage(json, source);
            OnHideMessage(json, source);
            OnWatchPickMessage(json, source);
        });

        // ポータル（netcompass://newtab）の検索窓からの、検索候補の問い合わせ。ほかのページからのメッセージは無視する
        {
            EventHandler<CoreWebView2WebMessageReceivedEventArgs> onEvent = (_, e) => AsyncHandler.Run(async () =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try
            {
                if (!tab.ShowingPortal || tab.WebView.CoreWebView2 != core) return;
                // NavigateToString のページの送信元は、環境によって data: か about:blank になる。外のサイト（http/https など）からのものだけ断る
                if (e.Source.StartsWith("http", StringComparison.OrdinalIgnoreCase) || e.Source.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return;
                using var doc = System.Text.Json.JsonDocument.Parse(e.WebMessageAsJson);
                var root = doc.RootElement;
                var kind = root.GetProperty("t").GetString();
                if (kind == "openset")
                {
                    _ = OpenTabSetFromPortalAsync(tab, root.GetProperty("name").GetString() ?? "");   // 新しいタブのページに並べたタブセット
                    return;
                }
                if (kind == "openanchor")
                {
                    _ = OpenAnchorFromPortal(tab, core, root.GetProperty("id").GetString() ?? "");   // 新しいタブのページに並べた「続きから読む」
                    return;
                }
                if (kind != "suggest") return;
                int id = root.GetProperty("id").GetInt32();
                string q = root.GetProperty("q").GetString() ?? "";
                string engine = root.GetProperty("engine").GetString() ?? "";
                if (q.Length == 0 || q.Length > 200) return;
                var list = !IsStealth && !tab.IsStealth && SuggestService.IsSupported(engine)
                    ? await SuggestService.GetAsync(engine, q, CancellationToken.None)
                    : new List<string>();
                if (!tab.ShowingPortal || tab.WebView.CoreWebView2 != core) return;
                core.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new { t = "suggest", id, q, list }));
            }
            catch (Exception ignoredEx9) { Program.LogIgnored("MainWindow.WireCore", ignoredEx9); }
        }, "MainWindow.WireCore.PortalMessage");
            core.WebMessageReceived += onEvent;
            tab.Unwire.Add(() => core.WebMessageReceived -= onEvent);
        }

        // 独自のパスワード保存（ログインフォームの送信の検知・保存済みの自動入力）
        {
            EventHandler<CoreWebView2WebMessageReceivedEventArgs> onEvent = (_, e) => { if (tab.HostWindow != this || tab.WireToken != token) return; OnPasswordMessage(tab, core, e); };
            core.WebMessageReceived += onEvent;
            tab.Unwire.Add(() => core.WebMessageReceived -= onEvent);
        }
        WatchProcessFailure(tab, core, token);
        {
            EventHandler<CoreWebView2FrameCreatedEventArgs> onEvent = (_, fe) => TrackFrame(tab, core, fe.Frame);
            core.FrameCreated += onEvent;
            tab.Unwire.Add(() => core.FrameCreated -= onEvent);
        }
        {   // ログイン欄が iframe の中にあるサイト（Apple など）
            EventHandler<CoreWebView2FrameCreatedEventArgs> onEvent = (_, fe) => HookPasswordFrame(tab, core, fe.Frame, token);
            core.FrameCreated += onEvent;
            tab.Unwire.Add(() => core.FrameCreated -= onEvent);
        }
        tab.PasswordHook = HookPasswordsAsync(core);
        // すでにある iframe（タブを移す前からのもの）も、このウィンドウにつなぎ直す
        foreach (var (frameCore, frame) in tab.Frames.ToList())
        {
            if (frameCore != core) continue;
            HookPasswordFrame(tab, core, frame, token);
            if (tab.PwFramesPolling.Contains(frame)) _ = PwPollFrameAsync(tab, core, frame, token);
        }

        core.Settings.IsBuiltInErrorPageEnabled = false;   // 最初の移動から、標準のエラー画面を出さない
        // WebView2 のエラー分類は大まかなので、詳しい理由は DevTools の通知から受け取る
        {
            var receiver = core.GetDevToolsProtocolEventReceiver("Network.loadingFailed");
            EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onEvent = (_, e) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(e.ParameterObjectAsJson);
                var p = doc.RootElement;
                if (p.GetProperty("type").GetString() == "Document")
                    tab.LastNetError = (p.GetProperty("errorText").GetString() ?? "", DateTime.UtcNow);
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.LoadingFailed", ex); }
        };
            receiver.DevToolsProtocolEventReceived += onEvent;
            tab.Unwire.Add(() => receiver.DevToolsProtocolEventReceived -= onEvent);
        }
        AsyncHandler.Run(async () => await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}"), "MainWindow.NetworkEnable");

        {
            EventHandler<CoreWebView2LaunchingExternalUriSchemeEventArgs> onEvent = (_, e) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            tab.LastExternalLaunch = DateTime.UtcNow;
            if (InternalName(e.Uri) != null) { e.Cancel = true; var iu = e.Uri; Dispatcher.BeginInvoke(new Action(() => ShowInternal(tab, core, iu))); return; }
            if (PortalPage.IsPortal(e.Uri)) { e.Cancel = true; Dispatcher.BeginInvoke(new Action(() => ShowPortal(tab, core))); return; }
            if (e.Uri.StartsWith(ErrorPage.ProceedPrefix, StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; return; }
            if (App.Settings.Data.BlockExternalApps) e.Cancel = true;   // 環境設定で「外部アプリを開かない」にしているとき
        };
            core.LaunchingExternalUriScheme += onEvent;
            tab.Unwire.Add(() => core.LaunchingExternalUriScheme -= onEvent);
        }

        {
            EventHandler<object> onEvent = (_, _) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            if (tab.WebView != wv) return;   // 休止で WebView2 が入れ替わったあとの通知
            tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "新しいタブ" : core.DocumentTitle;
            if (tab == _current) UpdateWindowTitle();
        };
            core.DocumentTitleChanged += onEvent;
            tab.Unwire.Add(() => core.DocumentTitleChanged -= onEvent);
        }
        {
            EventHandler<object> onEvent = (_, _) => AsyncHandler.Run(async () =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            var icon = await LoadFaviconAsync(core);
            if (tab.WebView != wv) return;   // 取得を待っている間に休止して、WebView2 が入れ替わった
            tab.Favicon = icon;
            if (!IsStealth) SiteIcons.Save(core.PageUrl(), tab.Favicon);   // 履歴画面で使う（Stealth は、見たサイトを残さない）
            if (tab == _current) AddressIcon.Source = tab.Favicon;
            // 登録済みのお気に入りにアイコンがまだ無ければ補う
            if (tab.Favicon != null && !string.IsNullOrEmpty(core.PageUrl()))
                App.Favorites.SetIconIfMissing(core.PageUrl(), tab.Favicon);
        }, "MainWindow.WireCore.FaviconChanged");
            core.FaviconChanged += onEvent;
            tab.Unwire.Add(() => core.FaviconChanged -= onEvent);
        }
        // 音: 鳴っているタブにスピーカーを出す。ミュートは休止して作り直しても引き継ぐ
        if (tab.IsMuted) core.IsMuted = true;
        {
            EventHandler<object> onEvent = (_, _) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try { if (tab.WebView == wv) tab.IsPlayingAudio = core.IsDocumentPlayingAudio; } catch (Exception ignoredEx10) { Program.LogIgnored("MainWindow.WireCore", ignoredEx10); }
        };
            core.IsDocumentPlayingAudioChanged += onEvent;
            tab.Unwire.Add(() => core.IsDocumentPlayingAudioChanged -= onEvent);
        }
        {
            EventHandler<object> onEvent = (_, _) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            try { if (tab.WebView == wv) tab.IsMuted = core.IsMuted; } catch (Exception ignoredEx11) { Program.LogIgnored("MainWindow.WireCore", ignoredEx11); }
        };
            core.IsMutedChanged += onEvent;
            tab.Unwire.Add(() => core.IsMutedChanged -= onEvent);
        }
        {
            EventHandler<CoreWebView2ContextMenuRequestedEventArgs> onEvent = (_, e) => { if (tab.HostWindow != this || tab.WireToken != token || !_tabs.Contains(tab)) return; ShowPageContextMenu(tab, core, e, null); };
            core.ContextMenuRequested += onEvent;
            tab.Unwire.Add(() => core.ContextMenuRequested -= onEvent);
        }
        {
            EventHandler<object> onEvent = (_, _) => { if (tab.HostWindow != this || tab.WireToken != token || !_tabs.Contains(tab)) return; OnHtmlFullScreen(tab, core); };
            core.ContainsFullScreenElementChanged += onEvent;
            tab.Unwire.Add(() => core.ContainsFullScreenElementChanged -= onEvent);
        }
        {
            EventHandler<CoreWebView2NewWindowRequestedEventArgs> onEvent = (_, e) => { if (tab.HostWindow != this || tab.WireToken != token || !_tabs.Contains(tab)) return; OnNewWindowRequested(tab, e); };
            core.NewWindowRequested += onEvent;
            tab.Unwire.Add(() => core.NewWindowRequested -= onEvent);
        }
        {
            EventHandler<object> onEvent = (_, _) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token || !_tabs.Contains(tab)) return;
            // window.close()：スクリプトで開かれたタブだけ閉じる（普通のタブはページから閉じさせない）
            if (tab.OpenedByScript)
                Dispatcher.BeginInvoke(new Action(() => { if (_tabs.Contains(tab)) CloseTab(tab); }));   // ピン留め・保護中は CloseTab が断る。先に閉じられていたら何もしない
        };
            core.WindowCloseRequested += onEvent;
            tab.Unwire.Add(() => core.WindowCloseRequested -= onEvent);
        }
        {
            EventHandler<CoreWebView2SourceChangedEventArgs> onEvent = (_, se) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            if (!se.IsNewDocument) ApplyUserScripts(core, false, cleanupStale: true);   // ページ内の移動（pushState など）：古い登録を整理して、新しい URL に合うスクリプトを実行
            if (tab == _current && !AddressBox.IsKeyboardFocusWithin)
                AddressBox.Text = DisplayUrl(tab);
            if (tab == _current) { UpdateSecurity(); UpdateStar(); }
            ApplyMemos(tab, core);   // ページ内の移動（pushState など）で URL が変わったら、そのページのメモに切り替える
            ApplyHighlights(tab, core);   // ハイライトも同様
            ApplyAnchors(tab, core);      // アンカーの目印も同様
            if (tab.ReaderOn) _ = IsoWorld.EvalAsync(core, ReaderScript.Close);   // 別の記事に移ったら、古い本文の表示を閉じる
        };
            core.SourceChanged += onEvent;
            tab.Unwire.Add(() => core.SourceChanged -= onEvent);
        }
        // 証明書にエラーがあるサイト：利用者が「危険を承知で開く」を選んだサイトだけ通す。
        // それ以外は止めて、NetCompass のエラー画面（選択肢つき）を出す
        {
            EventHandler<CoreWebView2ServerCertificateErrorDetectedEventArgs> onEvent = (_, e) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            ErrorPage.HandleCertError(e, IsStealth || tab.IsStealth);
        };
            core.ServerCertificateErrorDetected += onEvent;
            tab.Unwire.Add(() => core.ServerCertificateErrorDetected -= onEvent);
        }
        {
            EventHandler<CoreWebView2NavigationStartingEventArgs> onEvent = (_, e) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            if (WebViewUi.IsBlockedPage(e.Uri))   // 内部ページは開かない（取り消しは WebViewUi 側でも行う）
            {
                e.Cancel = true;
                if (tab == _current) { AddressBox.Text = DisplayUrl(tab); StatusText.Text = "このページは開けません"; }
                return;
            }
            if (e.Uri.StartsWith(ErrorPage.ProceedPrefix, StringComparison.OrdinalIgnoreCase))   // エラー画面の「危険を承知でアクセスする」
            {
                e.Cancel = true;
                string? target = ErrorPage.ParseProceedUrl(e.Uri);
                // 普通のWebサイトが netcompass://proceed?url=... へ移動させて、勝手に許可を増やすのを防ぐ。
                // いま NetCompass のエラー画面が出ていて、その画面が失敗したアドレスと同じときだけ受け付ける
                if (target != null && tab.ErrorUrl != null && string.Equals(target, tab.ErrorUrl, StringComparison.OrdinalIgnoreCase)
                    && (core.PageUrl() ?? "").StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    try { var tu = new Uri(target); ErrorPage.AllowCert(tu.Host, tu.Port, IsStealth || tab.IsStealth); } catch (Exception ignoredExP) { Program.LogIgnored("MainWindow.Proceed", ignoredExP); }
                    Dispatcher.BeginInvoke(new Action(() => { try { core.Navigate(target); } catch (Exception ignoredExN) { Program.LogIgnored("MainWindow.ProceedNavigate", ignoredExN); } }));
                }
                return;
            }
            if (InternalName(e.Uri) != null)
            {
                e.Cancel = true;
                var internalUrl = e.Uri;
                Dispatcher.BeginInvoke(new Action(() => ShowInternal(tab, core, internalUrl)));
                return;
            }
            ApplyUserAgent(tab, e.Uri);
            if (tab == _current && !e.IsRedirected && e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ClickSound.Play();
            tab.NavStartedAt = DateTime.UtcNow;
            tab.MainNavUri = e.Uri;
            if (PortalPage.IsPortal(e.Uri))   // エラー画面などのリンクから netcompass://newtab へ移るとき
            {
                e.Cancel = true;
                Dispatcher.BeginInvoke(new Action(() => ShowPortal(tab, core)));
                return;
            }
            if (!e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) { tab.ShowingStealthStart = false; tab.ShowingPortal = false; }
            ApplySiteZoom(tab, e.Uri, IsStealth || tab.IsStealth);   // サイトが変わったら、そのサイトの拡大率にする
            tab.BlockedCount = 0;
            if (tab.ReaderOn) { tab.ReaderOn = false; if (tab == _current) UpdateReaderBtn(); }
            tab.LastNetError = default;   // 前の移動の理由を持ち越さない
            if (tab.NavigatingToError) tab.NavigatingToError = false;   // 独自エラー画面への移動
            else tab.ErrorUrl = null;
            if (!tab.IsLoading) tab.Progress = 0;
            tab.IsLoading = true;
            tab.Finishing = false;
            tab.BarOpacity = 1;
            tab.Target = Math.Max(tab.Target, 20);
            KickProgress();
            if (tab == _current) RefreshState();
            if (tab == _current && e.Uri.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) && !AddressBox.IsKeyboardFocusWithin)
                AddressBox.Text = DisplayUrl(tab);   // about:blank へ移動中は、すぐに「about:blank」と見せる
        };
            core.NavigationStarting += onEvent;
            tab.Unwire.Add(() => core.NavigationStarting -= onEvent);
        }
        {
            EventHandler<CoreWebView2ContentLoadingEventArgs> onEvent = (_, _) => { if (tab.HostWindow != this || tab.WireToken != token) return; tab.MemoLive = false; tab.HighlightLive = false; tab.PageTranslated = false; ApplyNavLock(tab, core); tab.Target = Math.Max(tab.Target, 55); ApplyHideRules(core); ApplyUserScripts(core, true); };
            core.ContentLoading += onEvent;
            tab.Unwire.Add(() => core.ContentLoading -= onEvent);
        }
        {
            EventHandler<CoreWebView2DOMContentLoadedEventArgs> onEvent = (_, _) => { if (tab.HostWindow != this || tab.WireToken != token) return; tab.Target = Math.Max(tab.Target, 85); ApplyNavLock(tab, core); ApplyHideRules(core); ApplyMemos(tab, core); ApplyHighlights(tab, core); ApplyAnchors(tab, core); ApplyUserScripts(core, false); };
            core.DOMContentLoaded += onEvent;
            tab.Unwire.Add(() => core.DOMContentLoaded -= onEvent);
        }
        {
            EventHandler<CoreWebView2NavigationCompletedEventArgs> onEvent = (_, e) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            tab.IsLoading = false;
            tab.Finishing = true;
            if (tab == _current) UpdateSecurity();
            KickProgress();
            if (e.IsSuccess && App.Settings.Data.SaveHistory && !IsStealth && !tab.ShowingPortal)   // Stealth・ポータルは履歴に残さない
                App.History.Add(core.DocumentTitle, core.PageUrl());
            if (e.IsSuccess) IndexPageText(tab, core);   // 履歴の本文検索用に、ページの本文を控える（設定がオンで、対象のページだけ）
            tab.PendingUrl = null;   // 休止からの再開が済んだ
            if (e.IsSuccess)
            {
                App.ReadingList.RefreshTitle(core.PageUrl(), core.DocumentTitle);   // 「あとで読む」にURLだけで入れたものを、本物のタイトルにする
                RememberPageTitle(tab, core);   // ハイライト・メモのあるページは、スクラップブック用にタイトルを控える
                if (tab.SavedStateJson != null) _ = RestoreTabStateAsync(tab, core);
                else AutoScrollToAnchor(tab, core);   // 休止から戻したタブは、保存したスクロール位置を優先する
                AutoReader(tab, core);
                ContinueTranslation(tab, core);
            }
            else
            {
                tab.SavedStateJson = null;
                tab.SavedStateUrl = null;
                tab.ReaderOnLoad = false;   // 読み込みに失敗したら、あとで別のページを開いたときにリーダーモードにならないよう取り消す
            }
            SaveSession();
            if (tab == _current)
            {
                RefreshState();
                if (tab.BlockedCount > 0) StatusText.Text = $"広告を {tab.BlockedCount} 件ブロックしました";
            }

            // 読み込みに失敗したら、標準のエラー画面ではなく NetCompass のエラー画面を出す
            if (!e.IsSuccess && ErrorPage.ShouldReplace(e.WebErrorStatus) && tab.ErrorUrl == null)
                _ = ShowErrorUnlessDownloadAsync(tab, core, core.PageUrl(), e.WebErrorStatus, tab.NavStartedAt);
        };
            core.NavigationCompleted += onEvent;
            tab.Unwire.Add(() => core.NavigationCompleted -= onEvent);
        }
        {
            EventHandler<object> onEvent = (_, _) => { if (tab.HostWindow != this || tab.WireToken != token) return; if (tab == _current) RefreshState(); };
            core.HistoryChanged += onEvent;
            tab.Unwire.Add(() => core.HistoryChanged -= onEvent);
        }
        {
            EventHandler<object> onEvent = (_, _) =>
        {
            if (tab.HostWindow != this || tab.WireToken != token) return;
            if (tab == _current)
                StatusText.Text = string.IsNullOrEmpty(core.StatusBarText) ? "完了" : core.StatusBarText;
        };
            core.StatusBarTextChanged += onEvent;
            tab.Unwire.Add(() => core.StatusBarTextChanged -= onEvent);
        }
        {
            EventHandler<EventArgs> onEvent = (_, _) => { if (tab.HostWindow != this || tab.WireToken != token || tab.WebView != wv) return; bool byUser = tab.ProgrammaticZoom is not { } own || Math.Abs(own - Math.Round(wv.ZoomFactor, 3)) >= 0.001; OnZoomChanged(tab, wv); if (tab == _current) { if (byUser) ShowZoomStatus(wv.ZoomFactor); UpdateZoomText(); Dispatcher.BeginInvoke(new Action(() => { if (tab == _current) UpdateZoomText(); }), System.Windows.Threading.DispatcherPriority.ContextIdle); } };
            wv.ZoomFactorChanged += onEvent;
            tab.Unwire.Add(() => wv.ZoomFactorChanged -= onEvent);
        }
    }

    /// <summary>自作ポータル（netcompass://newtab）を表示する。毎回その場で組み立てるので、いつも最新の内容になる</summary>
    private void ShowPortal(BrowserTab tab, CoreWebView2 core)
    {
        // 移動の取り消しと外部アプリ起動の通知が続けて来ても、1回だけ表示する
        if ((DateTime.UtcNow - tab.LastPortalShown).TotalMilliseconds < 400) return;
        tab.LastPortalShown = DateTime.UtcNow;
        tab.ShowingPortal = true;
        tab.InternalPage = null;
        tab.ErrorUrl = null;
        string html;
        try { html = PortalPage.Build(IsStealth); }
        catch (Exception ignoredEx12) { Program.LogIgnored("MainWindow.ShowPortal", ignoredEx12); html = "<!DOCTYPE html><meta charset=\"utf-8\"><title>NetCompass ポータル</title><p>ポータルを表示できませんでした。</p>"; }
        core.NavigateToString(html);
        if (tab == _current) AddressBox.Text = DisplayUrl(tab);
    }

    private void Select(BrowserTab tab)
    {
        var prev = _current;
        if (prev != null) prev.LastActive = DateTime.UtcNow;   // 離れた時刻（休止の判断に使う）
        tab.LastActive = DateTime.UtcNow;
        if (_htmlFsTab != null && _htmlFsTab != tab) ExitHtmlFullScreen();   // 別のタブへ移るときは動画の全画面を終える
        if (prev != null && prev != tab && FindBar.Visibility == Visibility.Visible) _ = ClearFindAsync(prev);
        _current = tab;
        if (prev != null && prev != tab)
        {
            // 検索ボックスはタブごとの内容にする（切り替えた先に、前のタブの検索語が残らないように）
            prev.SearchText = SearchBox.Text;
            CloseSuggest();
            SetSearchText(tab.SearchText);
        }
        if (tab.Group is { Collapsed: true } cg) { cg.Collapsed = false; RefreshGroups(); }   // 折りたたまれたグループのタブを選んだら展開
        foreach (var t in _tabs)
        {
            t.IsSelected = t == tab;
            t.IsMultiSelected = false;   // ふつうのタブ切り替えで、同じサイトの一括選択は解除する
        }
        ApplyLayout();
        _tabPanel?.EnsureSelectedVisible();
        AddressBox.Text = DisplayUrl(tab);
        AddressIcon.Source = tab.Favicon;
        UpdateSecurity();
        UpdateStar();
        UpdateWindowTitle();
        UpdateZoomText();
        RefreshState();
        ApplyProgress();
        KickProgress();   // 別のウィンドウから移ってきたタブが読み込み中でも、バーが動くように（やることが無ければすぐ止まる）
        if (FindBar.Visibility == Visibility.Visible)
        {
            FindCount.Text = "";
            _lastFindKey = "";
            if (FindBox.Text.Length > 0) _findTimer.Start();
        }
        if (tab.IsSleeping) _ = WakeAsync(tab);   // 休止中のタブは、選んだときに読み込み直す
        SaveSession();
    }

    private void CloseTab(BrowserTab tab)
    {
        if (tab.IsProtected)
        {
            StatusText.Text = tab.IsPinned
                ? "ピン留めされたタブは閉じられません（右クリックでピン留めを外せます）"
                : "保護されたタブは閉じられません（右クリックで保護を解除できます）";
            return;
        }
        // 最後のタブを閉じると終了になる場合は、タブを外す前に確かめる
        if (_tabs.Count == 1 && !App.ConfirmClose(this)) return;
        int index = _tabs.IndexOf(tab);

        var src = TabUrl(tab);
        if (!string.IsNullOrEmpty(src) && src != "about:blank")
        {
            _closed.Insert(0, MakePlacement(tab, src) with
            {
                Title = tab.Title ?? "",
                Opener = tab.OpenerKey,
                History = IsStealth || !App.Settings.Data.SaveHistory ? new()
                    : MergeBackHistory(tab.SavedBackHistory, tab.IsSleeping ? new() : tab.LiveBackHistory),
            });
            if (_closed.Count > 10) _closed.RemoveAt(10);
        }

        if (tab == _htmlFsTab) LeaveHtmlFullScreen();
        if (InSplit(tab)) { _splitA = _splitB = null; ApplyLayout(); }
        _tabs.Remove(tab);
        DisposeTabWebView(tab);

        if (_tabs.Count == 0)
        {
            // 最後のタブを閉じてアプリを終えるときは、次回に復元しない。
            // タブを外して、ウィンドウを閉じる直前に保存する（先に空で保存すると、閉じる処理が途中で止まったときに、セッションだけ消えてしまう）
            if (IsOnlyWindow) SessionStore.Save(new SessionData(), immediate: true);
            Close();
            return;
        }
        if (tab == _current)
        {
            // リンクから開いたタブは、開いた元が残っていて見えていれば、そこへ戻る
            var parent = _tabs.FirstOrDefault(t => t.Key == tab.OpenerKey && t.Group is not { Collapsed: true });
            Select(parent ?? PickNextVisibleTab(index));
            FocusPage(_current!);
        }
        else SaveSession();
    }

    /// <summary>
    /// 表示中のページにキーボードフォーカスを移す。
    /// フォーカスを持っていたタブを閉じると、フォーカスの行き先が無くなって、次のキー入力（連続した Ctrl+W など）が
    /// ウィンドウに届かず警告音が鳴るので、閉じたあとに次のタブへ渡す。
    /// まだ読み込み前（休止からの再開中など）で WebView2 に渡せないときは、ウィンドウ自体にフォーカスを置く
    /// （ショートカットはウィンドウで受けているので、これでも動く）
    /// </summary>
    private void FocusPage(BrowserTab tab)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (tab != _current) return;
            if (tab.WebView.CoreWebView2 != null) tab.WebView.Focus();
            else Focus();
        }), DispatcherPriority.Input);
    }

    private static async Task<BitmapImage?> LoadFaviconAsync(CoreWebView2 core)
    {
        try
        {
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null) return null;
            var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ignoredEx13) { Program.LogIgnored("MainWindow.LoadFaviconAsync", ignoredEx13); return null; }
    }

    // ───────── 表示の更新 ─────────

    private void UpdateWindowTitle() => Title = $"{_current?.Title} - NetCompass{(IsStealth ? " (Stealth)" : "")}{(App.SafeMode ? "（セーフモード）" : "")}";

    private void UpdateZoomText()
    {
        var t = _current;
        // 休止中のタブは WebView2 が空なので、再開時に使う拡大率を見せる
        double z = t == null ? 1.0 : CurrentZoom(t);
        ZoomText.Text = $"{(int)Math.Round(z * 100)}%";
    }

    private void RefreshState()
    {
        UpdateAdBlockStatus();
        var core = _current?.WebView.CoreWebView2;
        BackBtn.IsEnabled = core?.CanGoBack ?? false;
        ForwardBtn.IsEnabled = core?.CanGoForward ?? false;
        bool loading = _current?.IsLoading ?? false;
        RefreshBtn.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        StopBtn.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        if (loading) StatusText.Text = "読み込み中...";
        else if (StatusText.Text == "読み込み中...") StatusText.Text = "完了";   // 読み込みが終わったのに表示が残らないように
    }

    // ───────── アドレスバーの読み込み表示 ─────────
    // WebView2 は読み込みの「％」を教えてくれないので、
    // 「開始 → コンテンツ到着 → DOM完成 → 完了」の段階に合わせて滑らかに伸ばしている。

    private static double Step(double p, double target)
        => p >= target ? p : Math.Min(target, p + Math.Max((target - p) * 0.08, 0.35));

    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };

    /// <summary>読み込みバーのタイマーを動かす（止まっていれば始める。やることが無くなれば TickProgress が自分で止める）</summary>
    private void KickProgress()
    {
        if (_windowClosed) return;
        if (!_progressTimer.IsEnabled) _progressTimer.Start();
    }

    private void TickProgress()
    {
        foreach (var t in _tabs)
        {
            if (t.IsLoading)
            {
                t.Target = Math.Min(t.Target + 0.04, 92);
                t.Progress = Step(t.Progress, t.Target);
                t.BarOpacity = 1;
            }
            else if (t.Finishing)
            {
                if (t.Progress < 100) t.Progress = Step(t.Progress, 100);
                else
                {
                    t.BarOpacity -= 0.07;
                    if (t.BarOpacity <= 0)
                    {
                        t.BarOpacity = 0; t.Progress = 0; t.Target = 0; t.Finishing = false;
                    }
                }
            }
        }
        ApplyProgress();
        if (!_tabs.Any(t => t.IsLoading || t.Finishing)) _progressTimer.Stop();   // バーを動かすタブが無くなったら止める
    }

    private void ApplyProgress()
    {
        if (_current == null) return;
        ProgressScale.ScaleX = _current.Progress / 100.0;
        ProgressRect.Opacity = _current.BarOpacity;
    }

    // ───────── ナビゲーション ─────────

    private void NavigateTo(string input)
    {
        if (_current?.WebView.CoreWebView2 == null) return;
        // 「y 猫」のように、登録した検索キーワードで始まる入力は、そのサイトの検索結果を開く
        if (KeywordSearch.TryMatch(input, App.Settings.Data.SearchKeywords) is { } kw) input = kw.Url;
        var url = UrlHelper.Normalize(input, App.Settings.SearchTemplate);
        if (url.Length == 0) return;
        if (InternalName(url) != null)
        {
            _current.LastInternalUrl = null;
            ShowInternal(_current, _current.WebView.CoreWebView2, url);
            _current.WebView.Focus();
            return;
        }
        if (PortalPage.IsPortal(url))
        {
            _current.LastPortalShown = DateTime.MinValue;
            ShowPortal(_current, _current.WebView.CoreWebView2);
            _current.WebView.Focus();
            return;
        }
        _current.WebView.CoreWebView2.Navigate(url);
        _current.WebView.Focus();
    }

    private void Back_Click(object s, RoutedEventArgs e) { if (TryCtrlClickNav(s)) return; if (_current?.WebView.CanGoBack == true) _current.WebView.GoBack(); }
    private void Forward_Click(object s, RoutedEventArgs e) { if (TryCtrlClickNav(s)) return; if (_current?.WebView.CanGoForward == true) _current.WebView.GoForward(); }
    private string DisplayUrl(BrowserTab tab)
        {
        var url = TabUrl(tab) ?? "";
        // 読み込み途中の about:blank は、ページのアドレスがまだ空のことがある。そのときは移動先の about:blank を見せる（空にして案内の文字を出さない）
        if (url.Length == 0 && tab.IsLoading && tab.MainNavUri is { } nav && nav.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase)) url = nav;
        return PortalPage.IsPortal(url) ? "" : UrlHelper.ToDisplay(url);   // ポータルでは空にして、案内の文字を出す
    }

    // エラー画面の最中は、失敗したURLをもう一度開く
    private void ReloadTab(BrowserTab? tab)
    {
        if (tab != null && tab.IsSleeping) { Select(tab); return; }   // 休止中のタブは、選ぶと読み込まれる
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null) return;
        if (tab.ErrorUrl != null) core.Navigate(tab.ErrorUrl);
        else if (tab.ShowingPortal && tab.InternalPage != null) { tab.LastInternalUrl = null; ShowInternal(tab, core, "netcompass://" + tab.InternalPage); }
        else if (tab.ShowingPortal) { tab.LastPortalShown = DateTime.MinValue; ShowPortal(tab, core); }   // ポータルは作り直して最新にする
        else core.Reload();
    }

    private void Refresh_Click(object s, RoutedEventArgs e) { if (!TryCtrlClickNav(s)) ReloadTab(_current); }
    private void Stop_Click(object s, RoutedEventArgs e) => _current?.WebView.CoreWebView2?.Stop();
    private void Home_Click(object s, RoutedEventArgs e) => NavigateTo(App.Settings.Data.HomeUrl);

    private void AddressBox_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CloseAddressSuggest();
        NavigateTo(AddressBox.Text);
    }
}
