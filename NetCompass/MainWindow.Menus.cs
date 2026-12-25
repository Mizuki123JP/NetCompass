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
    // ───────── ユーザーエージェント / ポップアップ / 検索エンジン ─────────

    internal static void ApplyUserAgent(BrowserTab tab, string? navigatingTo = null)
    {
        var core = tab.WebView.CoreWebView2;
        if (core == null) return;
        // ログイン・本人認証のページでは、Google などに拒まれないよう標準のユーザーエージェントを使う
        // （この場合は NetCompass の名前も付けない、素の標準のまま）
        string? ua = AuthFlow.IsAuthUrl(navigatingTo) ? null : App.Settings.BuildUserAgent(tab.DefaultUserAgent);
        core.Settings.UserAgent = ua ?? tab.DefaultUserAgent;
        SmoothScroll.Attach(core);
        ClientHints.Apply(core, core.Settings.UserAgent);   // Chrome / Edge 以外を名乗るときは、sec-ch-ua と navigator.userAgentData も隠す
        ForceFont.Apply(core);   // 「フォントを強制する」の設定を反映（変わっていなければ何もしない）
        // パスワード・フォーム入力の保存
        bool autofill = App.Settings.Data.SaveAutofill && !tab.IsStealth;   // Stealth はパスワード・フォームを保存しない
        core.Settings.IsPasswordAutosaveEnabled = false;   // パスワードの保存確認は Edge 標準ではなく、独自の画面（PasswordSaveWindow）で行う
        core.Settings.IsGeneralAutofillEnabled = false;   // 「保存されたデータ」の候補も Edge 標準ではなく、NetCompass の選択パネル（PasswordScript）で出す
        core.Settings.AreDevToolsEnabled = App.Settings.Data.DevToolsEnabled;
        core.Settings.IsZoomControlEnabled = App.Settings.Data.AllowZoomControl;
        core.Settings.IsPinchZoomEnabled = App.Settings.Data.AllowPinchZoom;
        core.Settings.IsSwipeNavigationEnabled = App.Settings.Data.AllowSwipeNav;
        try
        {
            var profile = core.Profile;
            profile.PreferredColorScheme = App.Settings.Data.ColorScheme switch
            {
                "Light" => CoreWebView2PreferredColorScheme.Light,
                "Dark" => CoreWebView2PreferredColorScheme.Dark,
                _ => CoreWebView2PreferredColorScheme.Auto,
            };
            profile.PreferredTrackingPreventionLevel = App.Settings.Data.TrackingPrevention switch
            {
                "None" => CoreWebView2TrackingPreventionLevel.None,
                "Basic" => CoreWebView2TrackingPreventionLevel.Basic,
                "Strict" => CoreWebView2TrackingPreventionLevel.Strict,
                _ => CoreWebView2TrackingPreventionLevel.Balanced,
            };
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.Menus.ApplyUserAgent", ignoredEx1); }
    }

    /// <summary>ユーザーエージェントの変更を、すべてのウィンドウ（Stealth も）・MiniView・ウォッチ用の確認ブラウザーのタブに反映する</summary>
    private void ApplyUserAgentAll()
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList())
            foreach (var t in w._tabs.ToList())
                try { ApplyUserAgent(t); } catch (Exception ex) { Program.LogIgnored("MainWindow.ApplyUserAgentAll", ex); }
        MiniViewWindow.ApplyUserAgentAll();
        WatchService.RefreshUserAgent();
    }

    private void UaMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, UaMenu)) return;
        UaMenu.Items.Clear();
        foreach (var name in SettingsStore.AgentNames)
        {
            var n = name;
            var mi = new MenuItem { Header = n, IsChecked = App.Settings.Data.UserAgent == n };
            mi.Click += (_, _) =>
            {
                App.Settings.Data.UserAgent = n;
                App.Settings.Save();
                ApplyUserAgentAll();
                ReloadTab(_current);
                StatusText.Text = "ユーザーエージェント: " + n;
            };
            UaMenu.Items.Add(mi);
        }
    }

    private void PopupBlock_Click(object s, RoutedEventArgs e)
    {
        App.Settings.Data.BlockPopups = ((MenuItem)s).IsChecked;
        App.Settings.Save();
    }

    private void AdBlock_Click(object s, RoutedEventArgs e)
    {
        App.Settings.Data.BlockAds = ((MenuItem)s).IsChecked;   // 以降の通信から効く（表示中のページは再読み込みで反映）
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>()) w.UpdateAdBlockStatus();
    }

    private void UpdateSearchTip()
        => SearchBox.ToolTip = $"検索 ({App.Settings.Data.SearchEngine})";

    private void SearchEngine_Click(object s, RoutedEventArgs e)
    {
        var cm = new ContextMenu { PlacementTarget = (UIElement)s, Placement = PlacementMode.Bottom, Style = (Style)FindResource("NcContextMenu") };
        foreach (var name in SettingsStore.EngineNames)
        {
            var n = name;
            var mi = new MenuItem { Header = n.Replace("_", "__"), IsChecked = App.Settings.Data.SearchEngine == n };
            mi.Click += (_, _) =>
            {
                App.Settings.Data.SearchEngine = n;
                App.Settings.Save();
                UpdateSearchTip();
                SearchBox.Focus();
            };
            cm.Items.Add(mi);
        }
        cm.IsOpen = true;
    }

    // ───────── ツール / ヘルプ メニュー ─────────

    private void DevTools_Click(object s, RoutedEventArgs e) => _current?.WebView.CoreWebView2?.OpenDevToolsWindow();
    private void TaskManager_Click(object s, RoutedEventArgs e)
        => TaskManagerWindow.ShowWindow(this,
            () => _tabs.Select(t => t.WebView.CoreWebView2?.Environment).FirstOrDefault(v => v != null),
            () => _tabs.Where(t => !t.IsSleeping).Select(t => (t.Title, t.WebView.CoreWebView2?.PageUrl() ?? "")).ToList());
    private void Settings_Click(object s, RoutedEventArgs e) => OpenSettings(-1);

    /// <summary>環境設定を開く。jumpOrdinal が 0 以上のときは、その項目（SettingsWindow.JumpItems の番号）の位置まで進めて開く</summary>
    private void OpenSettings(int jumpOrdinal)
    {
        var settings = new SettingsWindow { Owner = this, JumpOrdinal = jumpOrdinal };
        settings.SettingsApplied += (_, _) => RefreshSettings();
        SubWindow.Open(settings);
    }

    // OK と「適用」は、同じ反映処理を使う。キャンセルしても適用済みの設定は残す。
    private void RefreshSettings()
    {
        ApplyToolbarLayout();
        ApplyUserAgentAll();
        PopupBlockMenu.IsChecked = App.Settings.Data.BlockPopups;
        UpdateAdBlockStatus();
        HighlightPaletteMenu.IsChecked = App.Settings.Data.HighlightPalette;
        AnchorAutoScrollMenu.IsChecked = App.Settings.Data.AnchorAutoScroll;
        AnchorTicksMenu.IsChecked = App.Settings.Data.AnchorTicks;
        UpdateSearchTip();
        // 多段タブの設定は、開いているすべてのウィンドウに反映する
        foreach (var w in Application.Current.Windows.OfType<MainWindow>()) { w.ApplyTabSettings(); w.ApplyReaderSettings(); w.UpdateDomainHighlight(); w.ApplyMenuBarVisibility(); w.ApplyStatusBarMode(); }
        ThemeManager.ApplyTitleBarStyle();
        ThemeManager.RefreshChromeResources();   // MetroUI の「ファイル」の塗り方
    }

    private void About_Click(object s, RoutedEventArgs e) => AboutWindow.Show(this);

    private void CheckUpdate_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(() => UpdateNotifier.RunCheckAsync(manual: true), "MainWindow.CheckUpdate_Click");

    // ───────── キーボードショートカット ─────────

    private bool _ctrlWHeld;     // Ctrl+W を押したまま（離したら false）
    private DispatcherTimer? _ctrlWPoll;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")]
    private static extern short NativeGetAsyncKeyState(int vKey);

    /// <summary>Ctrl+W を押しているあいだ、キーの実際の状態を見張る。離したら「押したまま」の印を外す
    /// （WebView2 から転送されたキーでは KeyUp が届かないことがあっても、離したことを確実に知るため。押しているあいだだけ動く）</summary>
    private void WatchCtrlWHeld()
    {
        _ctrlWHeld = true;
        _ctrlWPoll ??= CreateCtrlWPoll();
        if (!_ctrlWPoll.IsEnabled) _ctrlWPoll.Start();
    }

    private DispatcherTimer CreateCtrlWPoll()
    {
        var t = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        t.Tick += (_, _) =>
        {
            bool wDown = (NativeGetAsyncKeyState(0x57) & 0x8000) != 0;   // W
            bool ctrlDown = (NativeGetAsyncKeyState(0x11) & 0x8000) != 0;   // Ctrl
            if (!wDown || !ctrlDown) { _ctrlWHeld = false; t.Stop(); }
        };
        return t;
    }

    private void Window_PreviewKeyDown(object s, KeyEventArgs e)
    {
        // ショートカット キーのカスタマイズで割り当てたキーを、もとの操作より先に見る（MainWindow.KeyBindings.cs）
        if (HandleMenuBarKey(e)) return;   // Alt の単体押し（MainWindow.MenuBar.cs）
        if (HandleCustomKeyBinding(e)) return;

        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        // IME が有効だと e.Key が ImeProcessed になるので、実際のキーを取り出す
        // どこにもフォーカスが無い間は、Alt を押していなくても Key.System で届くので、実際のキー（code）で判定する
        bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var code = e.Key == Key.System && !alt ? e.SystemKey : e.Key;
        // IME が受け取った扱いのキーも、Ctrl との組み合わせと F1～F12 は実際のキーで判定する。
        // NetCompass の入力欄では、変換中の操作（Ctrl+U、F7 など）を IME に任せる
        if (code == Key.ImeProcessed && Keyboard.FocusedElement is not TextBoxBase
            && (ctrl || e.ImeProcessedKey is >= Key.F1 and <= Key.F12))
            code = e.ImeProcessedKey;
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : code;
        // 日本語キーボードの「^」キー（Ctrl+^ で拡大）
        if (ctrl && !shift && key == Key.OemQuotes) { ZoomKey(1, false); e.Handled = true; return; }

        var sysKey = e.Key == Key.System ? e.SystemKey : key;
        // 追加のショートカット（v1.8.2）
        if (alt && !ctrl && !shift && sysKey == Key.M) { MemoAddAtCursor(); e.Handled = true; return; }          // Alt+M：メモを追加
        if (alt && !ctrl && !shift && sysKey == Key.K) { AnchorAddAtCursor(); e.Handled = true; return; }          // Alt+K：アンカーを打つ
        if (ctrl && alt && !shift && sysKey == Key.D) { AddAllTabsToFavorites_Click(s, e); e.Handled = true; return; } // Ctrl+Alt+D：すべてのタブをお気に入りに追加
        if (ctrl && shift && !alt && key == Key.M) { MemoList_Click(s, e); e.Handled = true; return; }              // Ctrl+Shift+M：メモの一覧
        if (ctrl && shift && !alt && key == Key.H) { HideElement_Click(s, e); e.Handled = true; return; }           // Ctrl+Shift+H：要素を非表示
        if (ctrl && shift && !alt && key == Key.W) { WatchPick_Click(s, e); e.Handled = true; return; }             // Ctrl+Shift+W：ページの一部をウォッチ
        if (ctrl && shift && !alt && key == Key.Y) { MiniViewVideo_Click(s, e); e.Handled = true; return; }         // Ctrl+Shift+Y：MiniViewで再生
        if (ctrl && shift && !alt && key == Key.O) { WatchList_Click(s, e); e.Handled = true; return; }             // Ctrl+Shift+O：ウォッチの一覧
        if (ctrl && !shift && !alt && key == Key.M) { if (_current != null) ToggleMute(_current); e.Handled = true; return; } // Ctrl+M：タブをミュート
        if (shift && !ctrl && !alt && key == Key.Escape) { TaskManager_Click(s, e); e.Handled = true; return; }     // Shift+Esc：タスクマネージャー
        if (ctrl && shift && !alt && key == Key.Delete) { ClearData_Click(s, e); e.Handled = true; return; }        // Ctrl+Shift+Delete：閲覧データの削除

        if (ctrl && shift && key == Key.A) { ToggleTabSearch(); e.Handled = true; }
        else if (ctrl && shift && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && key == Key.P) { ToggleCommandPalette(); e.Handled = true; }
        else if (ctrl && shift && code == Key.D) { ReadLaterAdd_Click(s, e); e.Handled = true; }
        else if (ctrl && shift && code == Key.L) { ReadingList_Click(s, e); e.Handled = true; }
        else if (ctrl && shift && code == Key.B) { Scrapbook_Click(s, e); e.Handled = true; }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && !ctrl && !shift
                 && ((e.Key == Key.System && e.SystemKey == Key.H) || (e.Key == Key.ImeProcessed && e.ImeProcessedKey == Key.H)))
        { HighlightShortcut(); e.Handled = true; }   // Alt+H：ハイライト（すでに引いてあれば解除）
        else if (ctrl && code == Key.Tab) { SwitchTab(shift ? -1 : 1); e.Handled = true; }
        else if (ctrl && code >= Key.D1 && code <= Key.D9)
        {
            int n = code - Key.D1;
            if (code == Key.D9) n = _tabs.Count - 1;
            if (n >= 0 && n < _tabs.Count) Select(_tabs[n]);
            e.Handled = true;
        }
        else if (ctrl && code == Key.O) { OpenFile_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.OemComma) { Settings_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.J) { Downloads_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.E) { FsReveal(); FocusSearch(); e.Handled = true; }
        else if (ctrl && code == Key.R) { Refresh_Click(s, e); e.Handled = true; }
        else if (code == Key.F6) { FsReveal(); AddressBox.Focus(); e.Handled = true; }
        else if (alt && e.Key == Key.System && e.SystemKey == Key.Home) { Home_Click(s, e); e.Handled = true; }
        else if (ctrl && shift && code == Key.T) { ReopenTab_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.T) { NewTab_Click(s, e); e.Handled = true; }
        else if (ctrl && shift && code == Key.N) { NewStealth_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.N) { NewWindow_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.W)
        {
            // 長押しで連続して閉じているとき、最後の1つは閉じずに止める（いったん離して押しなおすと閉じる。最初から1つなら、これまでどおり閉じる）
            bool repeat = e.IsRepeat || _ctrlWHeld;   // 転送されたキーでは IsRepeat が立たないことがあるので、離すまでの間も長押しとみなす
            WatchCtrlWHeld();
            if (!(repeat && _tabs.Count <= 1)) CloseTab_Click(s, e);
            e.Handled = true;
        }
        else if (ctrl && code == Key.L) { FsReveal(); AddressBox.Focus(); e.Handled = true; }
        else if (ctrl && (code == Key.F || code == Key.G)) { OpenFind(); e.Handled = true; }
        else if (ctrl && shift && code == Key.S) { Screenshot_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.S) { SaveHtml_Click(s, e); e.Handled = true; }
        else if (code == Key.F3)
        {
            if (FindBar.Visibility != Visibility.Visible) OpenFind();
            else _ = FindAsync(shift ? -1 : 1);
            e.Handled = true;
        }
        else if (ctrl && code == Key.H) { ShowHistory_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.D) { AddFavorite_Click(s, e); e.Handled = true; }
        else if (ctrl && code == Key.U) { ViewSource_Click(s, e); e.Handled = true; }
        else if (ctrl && (code == Key.OemPlus || code == Key.Add)) { ZoomKey(1, false); e.Handled = true; }
        else if (ctrl && (code == Key.OemMinus || code == Key.Subtract)) { ZoomKey(-1, false); e.Handled = true; }
        else if (ctrl && (code == Key.D0 || code == Key.NumPad0)) { ZoomKey(2, false); e.Handled = true; }
        else if (alt && e.Key == Key.System && e.SystemKey == Key.Left) { Back_Click(s, e); e.Handled = true; }
        else if (alt && e.Key == Key.System && e.SystemKey == Key.Right) { Forward_Click(s, e); e.Handled = true; }
        else if (code == Key.Escape)
        {
            if (_hideTab != null && _hideTab == _current)
            {
                _ = _hideTab.WebView.CoreWebView2?.ExecuteScriptAsync("window.__ncHide&&window.__ncHide.stop()");
                _hideTab = null;
            }
            else if (_htmlFsTab != null) ExitHtmlFullScreen();
            else if (FindBar.Visibility == Visibility.Visible) CloseFind();
            else if (_current?.ReaderOn == true) _ = (_current.WebView.CoreWebView2 is { } rc ? IsoWorld.EvalAsync(rc, ReaderScript.Escape) : null);
            else if (_current?.ErrorUrl != null && !_current.IsLoading) _ = _current.WebView.CoreWebView2?.ExecuteScriptAsync("window.__ncGameClose&&window.__ncGameClose()");   // エラー画面のミニゲームを閉じる
            else Stop_Click(s, e);
            e.Handled = true;
        }
        else if (code == Key.F5) { Refresh_Click(s, e); e.Handled = true; }
        else if (code == Key.F11) { FullScreen_Click(s, e); e.Handled = true; }
        else if (code == Key.F9 && !ctrl && !shift) { Reader_Click(s, e); e.Handled = true; }
        else if (code == Key.F12) { DevTools_Click(s, e); e.Handled = true; }
        else if (TryOpenMenuByKey(e)) e.Handled = true;   // Alt+F などでメニューを開く
    }
}
