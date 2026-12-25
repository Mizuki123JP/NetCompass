using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;

namespace NetCompass;

public partial class App : Application
{
    // アプリ全体で共有するデータ（どのウィンドウからも同じものを使う）
    // 旧名称(RetroBrowser)の保存フォルダーがあれば引き継ぐ。下のストアより先に実行される必要がある
    private static readonly bool _migrated = MigrateOldData();
    private static bool MigrateOldData()
    {
        try
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var oldDir = Path.Combine(root, "Retro" + "Browser");
            var newDir = Path.Combine(root, "NetCompass");
            if (Directory.Exists(oldDir) && !Directory.Exists(newDir)) Directory.Move(oldDir, newDir);
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("App.MigrateOldData", ignoredEx1); }
        return true;
    }

    // 設定・データのインポートで予約された復元を、各ストアがファイルを読み込む前に反映する（DataBackup.cs）。
    // 下のストア（Settings など）より先に実行される必要がある。再起動で渡された「前のプロセスの終了待ち」もここで行う
    private static readonly bool _importApplied = DataBackup.PrepareStartup();

    public App()
    {
        // 独自タイトルバーのボタン（最小化/最大化/元に戻す/閉じる）を全ウィンドウで動かす
        // SystemCommands は自分で処理を登録しないと動かないため、Window クラス全体に登録する
        Reg(SystemCommands.MinimizeWindowCommand, w => SystemCommands.MinimizeWindow(w),
            w => w.ResizeMode != ResizeMode.NoResize);
        Reg(SystemCommands.MaximizeWindowCommand, w => SystemCommands.MaximizeWindow(w),
            w => w.ResizeMode == ResizeMode.CanResize || w.ResizeMode == ResizeMode.CanResizeWithGrip);
        Reg(SystemCommands.RestoreWindowCommand, w => SystemCommands.RestoreWindow(w),
            w => w.ResizeMode == ResizeMode.CanResize || w.ResizeMode == ResizeMode.CanResizeWithGrip);
        Reg(SystemCommands.CloseWindowCommand, w => SystemCommands.CloseWindow(w), _ => true);

        // 画面スレッドで処理されなかった例外: 続けて大丈夫なものはログに残して続け、
        // それ以外は「保存して終了 / このまま続ける」を選んでもらう（OnDispatcherUnhandled）
        DispatcherUnhandledException += OnDispatcherUnhandled;
        TaskScheduler.UnobservedTaskException += (_, e) => { Program.LogOnly("回収されなかったタスクのエラー", e.Exception); e.SetObserved(); };

        // Windows のログオフ・シャットダウンでも、溜まっている保存を書き終える
        SessionEnding += OnSessionEnding;

        // 内容に合わせて大きさを決めるウィンドウ（メッセージ画面など）の右・下に、黒い余白が出ることがある。
        // 独自タイトルバー（WindowChrome）と SizeToContent を組み合わせると、枠の分の大きさが
        // 実際とずれて計算されることがあるため、全ウィンドウで大きさを計算し直す
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is not Window w) return;
                // 通知以外のウィンドウが開いたら、通知領域のアイコンは要らない。閉じたときは、終了するか通知領域に残るかを決める
                // 終了の確認の画面は数えない（開閉で、通知領域のアイコンが消えたり、終了の判定が走ったりしないように）
                bool exitConfirm = ReferenceEquals(w.Tag, RetroMessage.ExitConfirmTag);
                if (w is not WatchToast && !exitConfirm) LeaveResident();
                w.Closed -= OnWindowClosed;
                if (!exitConfirm) w.Closed += OnWindowClosed;
                w.Closing -= OnWindowClosing;
                if (!exitConfirm) w.Closing += OnWindowClosing;
                RefitToContent(w);
                SubWindow.BlockMinimize(w);
                // ウィンドウ自身の Resources にある色・アイコンも、テーマの対象にする
                try { ThemeManager.Register(w.Resources); } catch (Exception ignoredEx2) { Program.LogIgnored("App.App", ignoredEx2); }
            }));
    }

    private static System.Windows.Media.ImageSource? _appIcon;
    /// <summary>ウィンドウのアイコン（app.ico の 16x16 を使う。読み込めなければ null）</summary>
    internal static System.Windows.Media.ImageSource? AppIcon
    {
        get
        {
            if (_appIcon != null) return _appIcon;
            try
            {
                var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri("pack://application:,,,/app.ico"),
                    System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                var frame = dec.Frames.OrderBy(f => Math.Abs(f.PixelWidth - 16)).ThenByDescending(f => f.Format.BitsPerPixel).First();
                frame.Freeze();
                _appIcon = frame;
            }
            catch (Exception ignoredEx3) { Program.LogIgnored("App.AppIcon", ignoredEx3); }
            return _appIcon;
        }
    }

    /// <summary>
    /// 表示された直後に、SizeToContent の計算をいちどやり直して、ウィンドウの大きさを内容にぴったり合わせる
    /// （レイアウトが落ち着いてから行うため、少し遅らせて実行する）
    /// </summary>
    private static void RefitToContent(Window w)
    {
        var mode = w.SizeToContent;
        if (mode == SizeToContent.Manual) return;
        w.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (w.SizeToContent != mode) return;   // その間に変えられていたら何もしない
            w.SizeToContent = SizeToContent.Manual;
            w.SizeToContent = mode;
        }), System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    /// <summary>
    /// 画面スレッドで処理されなかった例外。
    ///  ・起きても続けて大丈夫なもの（WebView2 の破棄直後・キャンセル・ファイルや通信の失敗など）は、ログに残して続ける
    ///  ・それ以外は、画面の途中の処理が中断されて状態が中途半端になっているおそれがあるので、
    ///    毎回画面に出して、保存して終了するか、このまま続けるかを選んでもらう
    /// </summary>
    private void OnDispatcherUnhandled(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (Program.IsBenign(e.Exception))
        {
            Program.ReportBackground("エラーが発生しました", e.Exception);
            return;
        }
        if (Program.ReportUnexpected("予期しないエラーが発生しました", e.Exception))
        {
            try { QuitNow(1); } catch (Exception ignoredEx16) { Program.LogIgnored("App.OnDispatcherUnhandled", ignoredEx16); }   // 保存は OnExit の FlushStores が行う
        }
    }

    /// <summary>履歴・セッション・お気に入り・あとで読む は保存をまとめて行っているので、終了前に残りを書き出す</summary>
    /// <param name="clearHistory">「終了時に履歴を削除」を実行するか（まだ終了すると決まっていないときは false）</param>
    public static void FlushStores(bool clearHistory = true)
    {
        try { FlushStoresCore(clearHistory); }
        finally { ExitFlush.End(); }   // 終了しなかったとき（SessionEnding のあとに取り消されたなど）に、期限が残って以後の Flush が待たなくなるのを防ぐ
    }

    private static void FlushStoresCore(bool clearHistory)
    {
        if (clearHistory) ClearHistoryIfConfigured();   // 「終了時に履歴を削除」: 履歴の保存より先に空にする
        ExitFlush.Begin();   // 先に全部の書き込みを始めておく（そのあと各 Flush が、全体の期限まで完了を待つ）
        try { Settings.Flush(); } catch (Exception ignoredEx15) { Program.LogIgnored("App.FlushStores", ignoredEx15); }   // 設定は小さくて大事なので、期限を使い切る前の最初に待つ
        try { SessionStore.Flush(); } catch (Exception ignoredEx4) { Program.LogIgnored("App.FlushStores", ignoredEx4); }
        try { SessionBackup.Flush(); } catch (Exception ignoredEx5) { Program.LogIgnored("App.FlushStores", ignoredEx5); }
        try { History.Flush(); } catch (Exception ignoredEx6) { Program.LogIgnored("App.FlushStores", ignoredEx6); }
        try { Favorites.Flush(); } catch (Exception ignoredEx7) { Program.LogIgnored("App.FlushStores", ignoredEx7); }
        try { ReadingList.Flush(); } catch (Exception ignoredEx8) { Program.LogIgnored("App.FlushStores", ignoredEx8); }
        try { HideStore.Flush(); } catch (Exception ignoredEx9) { Program.LogIgnored("App.FlushStores", ignoredEx9); }
        try { WatchStore.Flush(); } catch (Exception ignoredExW2) { Program.LogIgnored("App.FlushStores", ignoredExW2); }
        try { WatchHistoryStore.Flush(); } catch (Exception ignoredExW4) { Program.LogIgnored("App.FlushStores", ignoredExW4); }
        try { WatchNotifyLog.Flush(); } catch (Exception ignoredExW5) { Program.LogIgnored("App.FlushStores", ignoredExW5); }
        try { TabSetStore.Flush(); } catch (Exception ignoredEx10) { Program.LogIgnored("App.FlushStores", ignoredEx10); }
        try { MemoStore.Flush(); } catch (Exception ignoredEx11) { Program.LogIgnored("App.FlushStores", ignoredEx11); }
        try { HighlightStore.Flush(); } catch (Exception ignoredEx12) { Program.LogIgnored("App.FlushStores", ignoredEx12); }
        try { PageTitleStore.Flush(); } catch (Exception ignoredExS1) { Program.LogIgnored("App.FlushStores", ignoredExS1); }
        try { SiteStore.Flush(); } catch (Exception ignoredEx13) { Program.LogIgnored("App.FlushStores", ignoredEx13); }
        try { UserScripts.Flush(); } catch (Exception ignoredEx14) { Program.LogIgnored("App.FlushStores", ignoredEx14); }
    }

    /// <summary>「終了時に閲覧履歴を削除する」がオンなら、履歴を空にしてすぐ書き出す（終了時・通知領域への常駐時・起動時に呼ぶ）</summary>
    internal static void ClearHistoryIfConfigured()
    {
        try { if (Settings.Data.ClearHistoryOnExit) History.Clear(); }
        catch (Exception ex) { Program.LogIgnored("App.ClearHistoryIfConfigured", ex); }
    }

    /// <summary>
    /// Windows のログオフ・シャットダウン。ここでは保存だけにする（履歴の削除は、実際に終了する OnExit か、次の起動の最初に行う）。
    /// 終了が取り消されて動き続けるときは、終了中の印を戻す
    /// </summary>
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        if (e.Cancel) return;
        NetCompass.MainWindow.SaveAllForExit();
        _shuttingDown = true;
        FlushStores(clearHistory: false);
        // このあと終了が進めば、下の処理は実行されない。実行されたときは、終了していない
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (Dispatcher.HasShutdownStarted) return;
            _shuttingDown = false;
            NetCompass.MainWindow.CancelExit();
        }), DispatcherPriority.ApplicationIdle);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { AnnouncementService.Stop(); } catch (Exception ignoredExA1) { Program.LogIgnored("App.OnExit", ignoredExA1); }
        try { WatchService.Shutdown(); } catch (Exception ignoredExW3) { Program.LogIgnored("App.OnExit", ignoredExW3); }
        WatchTray.Dispose();
        // 高速ダウンロードの途中のファイル（作業用の大きなファイル）を、残さず片付ける
        foreach (var d in Downloads.OfType<FastDownloadItem>().ToList())
            try { d.AbortForExit(); } catch (Exception ignoredExD1) { Program.LogIgnored("App.OnExit", ignoredExD1); }
        foreach (var d in Downloads.OfType<WebViewDownloadItem>().ToList())
            try { d.WaitForFinalize(); } catch (Exception ignoredExD2) { Program.LogIgnored("App.OnExit", ignoredExD2); }
        // メディアの保存の途中のファイルも、残さず片付ける
        foreach (var d in Downloads.OfType<MediaDownloadItem>().ToList())
            try { d.AbortForExit(); } catch (Exception ignoredExD3) { Program.LogIgnored("App.OnExit", ignoredExD3); }
        FlushStores();
        base.OnExit(e);
    }

    private static void Reg(RoutedCommand cmd, Action<Window> run, Func<Window, bool> can)
    {
        CommandManager.RegisterClassCommandBinding(typeof(Window), new CommandBinding(cmd,
            (s, _) => { if (s is Window w) run(w); },
            (s, e) => { e.CanExecute = s is Window w && can(w); e.Handled = true; }));
    }

    // ───────── 終了と、通知領域への常駐 ─────────
    // ウォッチ（バックグラウンドの確認）は NetCompass のプロセスが動いている間だけ働く。そのため、ウィンドウをすべて閉じたときに
    // 確認するウォッチが残っていれば、終了せずに通知領域（タスクトレイ）に残って、確認と通知を続ける。
    // 完全に終了するのは、アイコンのメニューの「終了」、ファイルメニューの「終了」で最後のウィンドウを閉じたとき、
    // 環境設定（ウォッチの一覧）で常駐をやめているとき、確認するウォッチが無いとき

    private static bool _resident;            // いま、ウィンドウが1つも無く、通知領域に残っている
    private static bool _shuttingDown;
    private static long _exitRequestedTick = -100000;

    /// <summary>ウィンドウが1つも無く、通知領域に残ってウォッチを続けている</summary>
    internal static bool IsResident => _resident;

    /// <summary>ファイルメニューの「終了」を選んだ（このあと最後のウィンドウが閉じたら、通知領域に残らず終了する）</summary>
    internal static void RequestExit() => _exitRequestedTick = Environment.TickCount64;

    // ───────── 本体と一緒に閉じるウィンドウ ─────────
    // 「ダウンロードの表示」などは、開いた元のウィンドウを閉じても残せるように持ち主（Owner）を付けていない。
    // そのため、本体（ブラウザーの画面）が1つも無くなったときは、ここで閉じる

    private static readonly HashSet<Window> _browserClosing = new();   // 画面に出ている状態で閉じ始めた本体

    private static bool IsBrowserWindow(Window w)
        => w is NetCompass.MainWindow { IsHiddenHost: false } or MiniViewWindow or WebAppWindow or PopupWindow;

    private static bool IsCompanion(Window w)
        => w is DownloadWindow || (w is AnnouncementWindow && w.Owner == null);

    private static void CloseCompanionsIfNoBrowser()
    {
        try
        {
            if (_shuttingDown || Current == null) return;
            var windows = Current.Windows.OfType<Window>().ToList();
            if (windows.Any(w => IsBrowserWindow(w) && w.IsVisible)) return;
            foreach (var w in windows.Where(IsCompanion)) w.Close();
        }
        catch (Exception ex) { Program.LogIgnored("App.CloseCompanionsIfNoBrowser", ex); }
    }

    private static void OnWindowClosed(object? sender, EventArgs e)
    {
        // ダウンロード待ちで隠れていた画面が後から閉じたときは、開いている一覧を勝手に閉じない
        bool browserClosed = sender is Window closed && _browserClosing.Remove(closed);
        try
        {
            Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (browserClosed) CloseCompanionsIfNoBrowser();
                CheckExit();
            }), DispatcherPriority.Background);
        }
        catch (Exception ex) { Program.LogIgnored("App.OnWindowClosed", ex); }
    }

    // ───────── ダウンロード中の終了の確認 ─────────

    private static readonly HashSet<DownloadItem> _abortAccepted = new();   // 「中止して終了」と答えた項目（二重に聞かない）
    private static bool _confirmingExit;

    /// <summary>
    /// 進行中のダウンロードがあれば「中止して終了しますか？」と確かめる。終了してよければ true。
    /// MetroUI では NetCompass の画面（終了の判定の対象外の印を付ける）、そのほかのテーマでは MessageBox を使う
    /// </summary>
    internal static bool ConfirmAbortDownloads()
    {
        var active = Downloads.Where(d => d.InProgress || d.IsFinalizing).ToList();
        if (active.All(_abortAccepted.Contains)) return true;
        if (_confirmingExit) return false;
        _confirmingExit = true;
        try
        {
            var message = $"ダウンロード中の項目が {active.Count} 件あります。\n中止して終了しますか？";
            bool yes = ThemeManager.IsMetro
                ? RetroMessage.Show(Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w is not WatchToast),
                    message, confirm: true, defaultNo: true, exitConfirm: true)
                : MessageBox.Show(message, "NetCompass", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            if (!yes) return false;
            _abortAccepted.UnionWith(active);
            return true;
        }
        finally { _confirmingExit = false; }
    }

    /// <summary>このウィンドウを閉じると終了することになる場合は、先にダウンロードを確かめる。閉じてよければ true</summary>
    internal static bool ConfirmClose(Window closing)
    {
        try
        {
            if (_shuttingDown || closing is WatchToast || Current == null || Current.Dispatcher.HasShutdownStarted) return true;
            // 本体を閉じるときは、一緒に閉じるウィンドウ（とその上の画面）を「残るウィンドウ」に数えない
            bool browser = IsBrowserWindow(closing) && closing.IsVisible;
            bool othersRemain = Current.Windows.OfType<Window>().Any(x => x != closing && x is not WatchToast && !IsOwnedBy(x, closing)
                && !(browser && (IsCompanion(x) || (SubWindow.OwnerOf(x) is { } o && IsCompanion(o))))
                // 画面に出ない入れ物は、ダウンロードのために WebView2 を預かっているときだけ数える
                && !(x is NetCompass.MainWindow { IsHiddenHost: true, HasParkedWebViews: false }));
            if (othersRemain) return true;
            // ダウンロード中の MiniView は、入れ物のウィンドウに預けて続けるので、終了しない
            if (closing is MiniViewWindow mini && NetCompass.MainWindow.WillParkMiniTab(mini.Tab)) return true;
            bool explicitExit = IsExplicitExit();
            if (!explicitExit && ShouldStayResident()) return true;   // 通知領域に残る（終了しない）
            if (!ConfirmAbortDownloads()) { _exitRequestedTick = -100000; return false; }
            if (explicitExit) RequestExit();   // 答えるのに時間がかかっても、「終了」を選んだことを忘れない
        }
        catch (Exception ex) { Program.LogIgnored("App.ConfirmClose", ex); }
        return true;
    }

    private static bool IsOwnedBy(Window window, Window owner)
    {
        for (var o = SubWindow.OwnerOf(window); o != null; o = SubWindow.OwnerOf(o))
            if (o == owner) return true;
        return false;
    }

    private static void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (e.Cancel || sender is not Window w) return;
        bool visibleBrowser = IsBrowserWindow(w) && w.IsVisible;
        if (!ConfirmClose(w)) { e.Cancel = true; return; }
        if (visibleBrowser) _browserClosing.Add(w);
        else _browserClosing.Remove(w);
        if (w is NetCompass.MainWindow main)
            try { main.ParkDownloadsBeforeClose(); }
            catch (Exception ex) { Program.LogIgnored("App.OnWindowClosing", ex); }
    }

    /// <summary>アプリの終了処理に入っている</summary>
    internal static bool IsExiting => _shuttingDown || Current == null || Current.Dispatcher.HasShutdownStarted;

    /// <summary>「中止して終了」と答えたダウンロードか</summary>
    internal static bool IsAbortAccepted(DownloadItem d) => _abortAccepted.Contains(d);

    /// <summary>「ファイル→終了」を選んだ直後で、バックグラウンド実行がオフ</summary>
    private static bool IsExplicitExit()
    {
        // 「ファイル→終了」でも、ウォッチ／公式お知らせのバックグラウンド実行がオンのときは通知領域に残る（完全に止めるのは、アイコンの「終了」）
        bool backgroundEnabled = Settings.Data.WatchAutoStart
            || (Settings.Data.AnnouncementsEnabled && Settings.Data.AnnouncementKeepRunning);
        return Environment.TickCount64 - _exitRequestedTick < 5000 && !backgroundEnabled;
    }

    /// <summary>ウィンドウが閉じたあとに呼ぶ。ウィンドウが残っていなければ、終了するか、通知領域に残るかを決める（通知は数えない）</summary>
    private static void CheckExit()
    {
        try
        {
            if (_shuttingDown || _confirmingExit || Current == null) return;
            bool explicitExit = IsExplicitExit();
            // 残っているのがダウンロード用の入れ物だけなら、見えないまま動かないよう、通知領域にアイコンを出す
            var open = Current.Windows.OfType<Window>().Where(w => w is not WatchToast).ToList();
            // （ダウンロード待ちで隠れているポップアップ・サイトのアプリも、入れ物と同じ扱い）
            if (open.Count > 0 && open.All(w => w is NetCompass.MainWindow { IsDownloadKeeperOnly: true }
                || (w is PopupWindow or WebAppWindow && w.IsLoaded && !w.IsVisible)))
            {
                EnterResident(quiet: !ShouldStayResident());
                return;
            }
            if (Current.Windows.OfType<Window>().Any(w => w is not WatchToast)) { _abortAccepted.Clear(); return; }   // まだ開いているウィンドウがある
            // 終了を取りやめたのにウィンドウが無いときは、見えないまま残らないように開き直す
            if (explicitExit || !ShouldStayResident()) { if (!QuitNow()) new NetCompass.MainWindow().Show(); return; }
            EnterResident();
        }
        catch (Exception ex) { Program.LogIgnored("App.CheckExit", ex); }
    }

    /// <summary>ウィンドウを閉じたあとも、ウォッチの確認を続けるか（設定がオンで、確認する項目があるとき）</summary>
    private static bool ShouldStayResident()
    {
        var cfg = Settings.Data;
        if (cfg.AnnouncementsEnabled && cfg.AnnouncementKeepRunning) return true;
        if (!cfg.WatchKeepRunning || !cfg.WatchEnabled) return false;
        try { return WatchStore.All().Any(w => w.Enabled); }
        catch (Exception ex) { Program.LogIgnored("App.ShouldStayResident", ex); return false; }
    }

    private static void EnterResident(bool quiet = false)
    {
        if (_resident) return;
        // アイコンを出せないと、見えないまま動き続けてしまう。そのときは終了する
        if (!WatchTray.Show(quiet)) { if (!QuitNow()) new NetCompass.MainWindow().Show(); return; }
        _resident = true;
        ClearHistoryIfConfigured();   // ウィンドウをすべて閉じた時点で、終了したものとして履歴を消す
        // 閉じる直前に保存したタブの状態を、すぐファイルに書いておく（このあとすぐ開き直しても、古い内容を読まないように）
        try { SessionStore.Flush(); } catch (Exception ex) { Program.LogIgnored("App.EnterResident", ex); }
        NetCompass.MainWindow.PrepareReopen();   // App には Application.MainWindow があるので、クラス名は名前空間つきで書く   // 次にウィンドウを開くときは、起動したときと同じように前回のタブを復元する
    }

    private static void LeaveResident()
    {
        if (!_resident) return;
        _resident = false;
        WatchTray.Hide();
    }

    /// <summary>終了する。ダウンロードの確認で取りやめたときは false</summary>
    private static bool QuitNow(int exitCode = 0)
    {
        if (_shuttingDown) return true;
        if (!ConfirmAbortDownloads()) return false;
        _shuttingDown = true;
        NetCompass.MainWindow.SaveAllForExit();   // Shutdown がウィンドウを閉じ始める前に、全ウィンドウ分を保存する
        Current?.Shutdown(exitCode);
        return true;
    }

    /// <summary>通知領域のアイコンから、ウィンドウを開く</summary>
    internal static void OpenFromTray() => OpenExternal(new List<string>());

    /// <summary>通知領域のアイコンの「終了」</summary>
    internal static void QuitFromTray() => _ = QuitNow();

    // ───────── 起動（コマンドライン引数・1プロセスだけで動かす） ─────────

    private static List<string> _startupTargets = new();

    /// <summary>起動時にコマンドラインで渡されたURL・ファイル（最初のウィンドウが1回だけ受け取る）</summary>
    public static List<string> TakeStartupTargets()
    {
        var t = _startupTargets;
        _startupTargets = new();
        return t;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppProxy.Install(Settings.Data.ProxyServer);   // どの通信よりも先に
        // 最後のウィンドウを閉じても、すぐには終了しない（ウォッチの確認を続けるため、通知領域に残ることがある）。
        // 終了するかどうかは、ウィンドウが閉じるたびに CheckExit で決める
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // タスクバーのメニュー（ジャンプリスト）から渡される命令。URLやファイルとは区別して扱う
        // インストールしたサイトのアプリ（--app=ID）も、命令として扱う（ショートカット・ピン留めから起動される）
        var commands = e.Args.Where(a => a == CmdNewWindow || a == CmdNewStealth || WebAppStore.ParseArg(a) != null).Distinct().ToList();
        var targets = e.Args.Select(ResolveTarget).Where(t => t != null).Select(t => t!).ToList();
        // ログイン時の自動起動：ウィンドウは開かず、通知領域に常駐してウォッチの確認だけを始める
        bool background = e.Args.Contains(WatchAutoStart.Arg);

        if (!SingleInstance.TryBecomePrimary())
        {
            if (background) { Shutdown(); return; }   // すでに動いているので、何もしない（ウィンドウも出さない）
            // すでに NetCompass が動いている → そちらで開いてもらって、自分は終了する
            if (SingleInstance.SendToPrimary(commands.Concat(targets))) { Shutdown(); return; }
            // 渡せなかったとき（相手が固まっているなど）。そのまま別に起動すると、2つのプロセスが同じデータファイルへ
            // 書き込み、あとから書いた方で上書きされてしまう。そのため、確認してから起動する（標準は起動しない）
            // この時点ではまだテーマを読み込んでいないので、先に反映する
            try { ThemeManager.SetCustom(Settings.Data.CustomThemeHue, Settings.Data.CustomThemeSat); ThemeManager.Apply(Settings.Data.Theme); } catch (Exception ignoredExTheme) { Program.LogIgnored("App.OnStartup.SecondTheme", ignoredExTheme); }
            bool start = RetroMessage.Ask(
                "NetCompass はすでに起動していますが、そちらに接続できませんでした（応答していない可能性があります）。\r\n\r\n"
                + "固まっているときは、タスクマネージャーで終了してから、もう一度起動してください。\r\n\r\n"
                + "このまま別に起動しますか？\r\n（履歴・お気に入りなどの保存が、先に動いている方と重なり、あとから書いた方が残ります）",
                defaultNo: true);
            if (!start) { Shutdown(); return; }
        }
        else
        {
            SingleInstance.StartServer(list => Dispatcher.BeginInvoke(() => OpenExternal(list)));
            SetupJumpList();
        }

        try { ThemeManager.SetCustom(Settings.Data.CustomThemeHue, Settings.Data.CustomThemeSat); ThemeManager.Apply(Settings.Data.Theme); } catch (Exception ignoredEx14) { Program.LogIgnored("App.OnStartup", ignoredEx14); }   // 色のテーマ（失敗しても、標準の色で起動する）
        _startupTargets = targets;
        ClearHistoryIfConfigured();   // 前回、強制終了などで消せなかった履歴も、起動の最初に消す（常駐だけの起動でも実行される）
        WatchAutoStart.Sync();   // 自動起動の登録先（exe の場所）が変わっていたら直す
        AnnouncementService.Start();   // 公式お知らせをバックグラウンドで受信する
        ReportService.Start();         // 匿名レポート（許可されているときだけ送る）
        if (background)
        {
            // 確認するウォッチが無いときは、何も出さずに終了する（あとで NetCompass を起動したときに、ふつうに使える）
            if (!ShouldStayResident()) { QuitNow(); return; }
            WatchService.Start();
            EnterResident(quiet: true);
            return;
        }
        try
        {
            // サイトのアプリだけを起動したときは、ブラウザーのウィンドウを開かない（前回のタブは、あとでウィンドウを開いたときに復元される）
            var appIds = commands.Select(WebAppStore.ParseArg).Where(id => id != null).Select(id => id!).ToList();
            bool appOpened = false;
            foreach (var id in appIds) appOpened |= WebAppWindow.Open(id);
            if (appIds.Count > 0 && !appOpened)
                RetroMessage.Show(null, "このアプリは見つかりませんでした（アンインストールされた可能性があります）。\nNetCompass を開きます。", "NetCompass");
            if (commands.Contains(CmdNewStealth)) new MainWindow(true).Show();
            else if (!appOpened || commands.Contains(CmdNewWindow) || targets.Count > 0) new MainWindow().Show();
            WatchService.Start();
            UpdateNotifier.StartBackgroundCheck();   // 新しい版のお知らせ（起動の少し後に、裏で1回だけ確認する）
        }
        catch (Exception ex)
        {
            Program.Report("ウィンドウを開けませんでした", ex);
            Shutdown(1);
        }
    }

    // ───────── タスクバーのアイコンを右クリックしたときのメニュー（ジャンプリスト） ─────────

    private const string CmdNewWindow = "--new-window";
    private const string CmdNewStealth = "--new-stealth";

    /// <summary>「新しいウィンドウ」「新しい Stealth ウィンドウ」をタスクバーのメニューに追加する</summary>
    private void SetupJumpList()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var list = new JumpList { ShowRecentCategory = true, ShowFrequentCategory = false };
            list.JumpItems.Add(new JumpTask
            {
                Title = "新しいウィンドウ",
                Description = "新しいウィンドウを開きます",
                ApplicationPath = exe,
                Arguments = CmdNewWindow,
                IconResourcePath = exe,
                IconResourceIndex = 0,
            });
            list.JumpItems.Add(new JumpTask
            {
                Title = "新しいStealth ウィンドウ",
                Description = "新しい Stealth ウィンドウを開きます",
                ApplicationPath = exe,
                Arguments = CmdNewStealth,
                IconResourcePath = exe,
                IconResourceIndex = 0,
            });
            JumpList.SetJumpList(this, list);
            list.Apply();
        }
        catch (Exception ignoredEx15) { Program.LogIgnored("App.SetupJumpList", ignoredEx15); }   // 追加できなくても、ブラウザーの動作には影響しない
    }

    /// <summary>他のプロセスから渡されたURL・ファイルを、いまのウィンドウの新しいタブで開く（空ならウィンドウを前に出すだけ）</summary>
    internal static void OpenExternal(List<string> targets)
    {
        // インストールしたサイトのアプリ（ショートカットから、NetCompass が動いている間に起動されたとき）
        var appIds = targets.Where(t => WebAppStore.ParseArg(t) != null).ToList();
        if (appIds.Count > 0)
        {
            targets.RemoveAll(t => WebAppStore.ParseArg(t) != null);
            bool opened = false;
            foreach (var a in appIds) opened |= WebAppWindow.Open(WebAppStore.ParseArg(a)!);
            if (!opened)
                RetroMessage.Show(null, "このアプリは見つかりませんでした（アンインストールされた可能性があります）。", "NetCompass");
            if (targets.Count == 0) return;
        }

        // タスクバーのメニューからの命令（新しいウィンドウ／新しい Stealth ウィンドウ）
        bool stealth = targets.RemoveAll(t => t == CmdNewStealth) > 0;
        bool newWindow = targets.RemoveAll(t => t == CmdNewWindow) > 0;
        if (stealth || newWindow)
        {
            Window nw;
            if (stealth) nw = new MainWindow(true);
            else { _startupTargets = targets; nw = new MainWindow(); }
            nw.Show();
            if (nw.WindowState == WindowState.Minimized) nw.WindowState = WindowState.Normal;
            nw.Activate();
            return;
        }

        // 外のアプリのリンクは、通常のウィンドウで開く（Stealth のウィンドウには出さない）
        var wins = Current.Windows.OfType<MainWindow>().Where(x => !x.IsStealth && !x.IsHiddenHost).ToList();
        var w = wins.FirstOrDefault(x => x.IsActive) ?? wins.LastOrDefault();
        if (w == null)
        {
            _startupTargets = targets;
            new MainWindow().Show();   // 通知領域に残っていたときも、ここから開く（前回のタブの復元は EnterResident で準備してある）
            return;
        }
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        if (targets.Count > 0) _ = w.OpenTargetsAsync(targets);
    }

    /// <summary>
    /// コマンドライン引数・ドロップされたファイルを、開けるURLにする。
    /// 実在するファイルは file:// に、.url（インターネットショートカット）は中のURLに。「-」で始まるオプションは無視する
    /// </summary>
    public static string? ResolveTarget(string arg)
    {
        arg = (arg ?? "").Trim().Trim('"');
        if (arg.Length == 0 || arg.StartsWith('-')) return null;
        try
        {
            if (File.Exists(arg))
            {
                var full = Path.GetFullPath(arg);
                if (full.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var line in File.ReadLines(full))
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                            return line.Substring(4).Trim();
                }
                return new Uri(full).AbsoluteUri;
            }
        }
        catch (Exception ignoredEx16) { Program.LogIgnored("App.ResolveTarget", ignoredEx16); }
        return arg;   // URLや検索語はそのまま（開くときに UrlHelper が処理する）
    }

    public static FavoritesStore Favorites { get; } = new();
    public static HistoryStore History { get; } = new();
    /// <summary>「あとで読む」リスト（お気に入りとは別に管理する）</summary>
    public static ReadingListStore ReadingList { get; } = new();
    public static SettingsStore Settings { get; } = new();
    public static ObservableCollection<DownloadItem> Downloads { get; } = new();
}
