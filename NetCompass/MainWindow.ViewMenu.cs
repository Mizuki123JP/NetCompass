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
    // ───────── 表示 メニュー ─────────

    private void ViewLinkBar_Click(object s, RoutedEventArgs e)
        => LinkBarBorder.Visibility = ((MenuItem)s).IsChecked ? Visibility.Visible : Visibility.Collapsed;
    private void ViewStatusBar_Click(object s, RoutedEventArgs e)
        => StatusBarBorder.Visibility = ((MenuItem)s).IsChecked ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>ユーザー操作で拡大率を変える。ZoomFactorChanged の通知に頼らず、右下の倍率表示もここで更新する</summary>
    private void SetZoomByUser(double zoom)
    {
        var tab = _current;
        if (tab == null) return;
        tab.ProgrammaticZoom = null;   // 前の「自分で設定した」印が残っていると、この変更を記憶し損ねるので消す
        zoom = Math.Clamp(Math.Round(zoom, 2), 0.25, 5.0);   // 0.1 ずつ足し引きしても 1.2000000000000002 のような誤差を溜めない
        tab.WebView.ZoomFactor = zoom;
        if (tab.IsSleeping) tab.SavedZoom = zoom;   // 休止中のタブは、再開したときにこの拡大率で開く
        OnZoomChanged(tab, tab.WebView);   // ZoomFactorChanged が届かなくても、サイトごとの拡大率をここで記憶する（届いて二重に呼ばれても結果は同じ）
        UpdateZoomText();
        // 反映が遅れて届く場合に備えて、少し後にもう一度表示を合わせる
        Dispatcher.BeginInvoke(new Action(UpdateZoomText), System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    // ── キーボードでの拡大・縮小（d: 1=拡大, -1=縮小, 2=100%） ──
    // WPF 側のキー処理と、ページ側スクリプトからの通知のどちらからも来うる。1回の押下で1回だけ実行する
    // （ページにフォーカスがあるときは、WebView2 標準のズームを止めて、こちらで一元的に処理する）
    /// <summary>メッセージを送ってきたフレームが、タブのページ自身（トップ）と同じオリジンか。別オリジンの iframe（広告など）からの通知は受けない</summary>
    private static bool SameOriginSource(string? source, string? pageSource)
    {
        bool aWeb = IsWebSource(source, out var a), bWeb = IsWebSource(pageSource, out var b2);
        if (aWeb && bWeb)
            return string.Equals(a!.Scheme, b2!.Scheme, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Host, b2.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b2.Port;
        // どちらも http(s) でないページ（about:blank・data:・自作ページなど）は、オリジンが比べられない。
        // 標準のズームを止めている以上、ここで弾くとキーが効かなくなるので受ける。片方だけ http(s) なら（別のページのフレーム）受けない
        return !aWeb && !bWeb;
    }

    private static bool IsWebSource(string? url, out Uri? uri)
    {
        uri = null;
        return Uri.TryCreate(url, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https");
    }

    /// <summary>いまのタブの拡大率。休止中の WebView2 は空（1.0）なので、再開時に使う値を返す</summary>
    private static double CurrentZoom(BrowserTab tab)
        => tab.IsSleeping && tab.SavedZoom > 0 ? tab.SavedZoom : tab.WebView.ZoomFactor;

    private long _zoomKeyStamp;   // Stopwatch のタイムスタンプ（TickCount64 は約15.6ms刻みで、20ms の判定には粗すぎる）
    private bool _zoomKeyFromPage;

    private void ZoomKey(int d, bool fromPage)
    {
        long now = Stopwatch.GetTimestamp();
        if (_zoomKeyStamp != 0 && Stopwatch.GetElapsedTime(_zoomKeyStamp, now).TotalMilliseconds < 30 && _zoomKeyFromPage != fromPage) return;   // 同じ押下が別の経路からも来た
        _zoomKeyStamp = now;
        _zoomKeyFromPage = fromPage;
        if (d > 0 && d != 2) ZoomIn_Click(this, new RoutedEventArgs());
        else if (d < 0) ZoomOut_Click(this, new RoutedEventArgs());
        else ZoomReset_Click(this, new RoutedEventArgs());
    }

    /// <summary>ページ側で押された拡大・縮小のキーを受けるスクリプト（最上位フレームだけ。iframe の中のキーは WebView2 標準のズームに任せる）。標準のズームは止めて、通知だけ送る</summary>
    private static async Task HookZoomKeysAsync(CoreWebView2 core)
    {
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                "(function(){if(window!==window.top)return;window.addEventListener('keydown',function(e){"
                + "if(!e.isTrusted||e.defaultPrevented||!e.ctrlKey||e.altKey||e.metaKey)return;"   // ページ自身がこのキーを使っているとき（Figma・スプレッドシートなど）は何もしない
                + "var c=e.code,k=e.key,d=0;"
                + "if(k==='+'||k==='='||k==='^'||c==='Equal'||c==='NumpadAdd')d=1;"
                + "else if(!e.shiftKey&&(c==='Minus'||c==='NumpadSubtract'||k==='-'))d=-1;"
                + "else if(!e.shiftKey&&(c==='Digit0'||c==='Numpad0'))d=2;"
                + "if(!d)return;"
                + "e.preventDefault();"
                + "try{window.chrome.webview.postMessage({t:'zoomKey',d:d});}catch(_){}"
                + "},false);})();");
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.ViewMenu.HookZoomKeysAsync", ex); }
    }

    private void ZoomIn_Click(object s, RoutedEventArgs e) { if (_current != null) SetZoomByUser(CurrentZoom(_current) + 0.1); }
    private void ZoomOut_Click(object s, RoutedEventArgs e) { if (_current != null) SetZoomByUser(CurrentZoom(_current) - 0.1); }
    /// <summary>ステータスバーの倍率をクリック：倍率の一覧を出す</summary>
    private void ZoomMenu_Click(object s, RoutedEventArgs e)
    {
        if (_current == null) return;
        var cm = new ContextMenu { PlacementTarget = (UIElement)s, Placement = PlacementMode.Top, Style = (Style)FindResource("NcContextMenu") };
        int now = (int)Math.Round(CurrentZoom(_current) * 100);
        foreach (var percent in new[] { 200, 175, 150, 125, 110, 100, 90, 75, 50 })
        {
            var mi = new MenuItem { Header = percent + "%", IsChecked = percent == now };
            mi.Click += (_, _) => SetZoomByUser(percent / 100.0);
            cm.Items.Add(mi);
        }
        cm.IsOpen = true;
    }

    private void ZoomReset_Click(object s, RoutedEventArgs e) => SetZoomByUser(1.0);

    private WindowState _fsPrevState = WindowState.Normal;
    private Rect _fsPrevBounds;

    // タイトルバーの高さはテーマで変わる（クラシックグレーは Win2000 風で低い）ので、ThemeManager に任せる
    private static System.Windows.Shell.WindowChrome MakeChrome(bool fullScreen) => ThemeManager.CreateChrome(fullScreen);

    private void FullScreen_Click(object s, RoutedEventArgs e)
    {
        if (_htmlFsTab != null) { ExitHtmlFullScreen(); return; }   // 動画の全画面中は、まずそれを終える
        if (WindowStyle == WindowStyle.None) ExitFullScreen();
        else EnterFullScreen();
        ApplyFullScreenUi();
    }

    private void EnterFullScreen()
    {
        // 元に戻すときのために、今の状態（最大化かどうかと、通常時の大きさ）を覚えておく
        _fsPrevState = WindowState;
        _fsPrevBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        var rc = NativeScreen.MonitorRect(new System.Windows.Interop.WindowInteropHelper(this).Handle);

        System.Windows.Shell.WindowChrome.SetWindowChrome(this, MakeChrome(true));
        // 「最大化」のままだとタスクバーを避けた大きさになるので、通常状態にしてモニター全体に広げる
        WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.None;

        var tx = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
        if (rc != null && tx != null)
        {
            var m = tx.Value;
            var tl = m.Transform(new Point(rc.Value.Left, rc.Value.Top));
            var br = m.Transform(new Point(rc.Value.Right, rc.Value.Bottom));
            Left = tl.X;
            Top = tl.Y;
            Width = br.X - tl.X;
            Height = br.Y - tl.Y;
            Topmost = true;      // タスクバーより前に出す
        }
        else WindowState = WindowState.Maximized;
    }

    private void ExitFullScreen()
    {
        Topmost = false;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, MakeChrome(false));
        WindowStyle = WindowStyle.SingleBorderWindow;
        ThemeManager.ApplyChrome(this);   // Windows 標準のタイトルバーの設定なら、独自の枠を外し直す
        Left = _fsPrevBounds.Left;
        Top = _fsPrevBounds.Top;
        Width = _fsPrevBounds.Width;
        Height = _fsPrevBounds.Height;
        WindowState = _fsPrevState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
    }

    private BrowserTab? _hideTab;   // 「選択して要素を非表示」のモード中のタブ

    private static string? HideHost(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")
            ? u.Host.ToLowerInvariant() : null;

    /// <summary>保存済みの非表示ルールをページに反映する。force=true なら、ルールが空でも（解除のために）実行する</summary>
    private void ApplyHideRules(Microsoft.Web.WebView2.Core.CoreWebView2 core, bool force = false)
    {
        if (App.SafeMode) return;
        var host = HideHost(core.PageUrl());
        if (host == null) return;
        var rules = HideStore.Get(host);
        if (rules.Count == 0 && !force) return;
        _ = core.ExecuteScriptAsync(HideElementScript.Apply(rules));
    }

    private void HideElement_Click(object s, RoutedEventArgs e)
    {
        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null || tab.ShowingPortal) return;
        _hideTab = tab;
        _ = core.ExecuteScriptAsync(HideElementScript.Start(HideHost(core.PageUrl()) != null && !IsStealth));
        tab.WebView.Focus();   // メニューから開始するとフォーカスがページに無く、Esc がページに届かないため
    }

    /// <summary>MiniView の右クリックから：その小窓のページで「選択して要素を非表示」を始める。
    /// 隠したセレクターの保存は、タブの持ち主のウィンドウ（WireCore の通知の受け取り）が行う</summary>
    private void HideElementInMini(BrowserTab tab, Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        _ = core.ExecuteScriptAsync(HideElementScript.Start(HideHost(core.PageUrl()) != null && !tab.IsStealth));
        tab.WebView.Focus();   // メニューから開始するとフォーカスがページに無く、Esc がページに届かないため
    }

    /// <summary>MiniView の右クリックから：このサイトに保存された非表示設定を解除して、小窓のページを読み込み直す</summary>
    private void HideResetInMini(Microsoft.Web.WebView2.Core.CoreWebView2 core, string host)
    {
        if (HideStore.Get(host).Count == 0) return;
        HideStore.Clear(host);
        core.Reload();
    }

    private void HideReset_Click(object s, RoutedEventArgs e)
    {
        var core = _current?.WebView.CoreWebView2;
        var host = core == null ? null : HideHost(core.PageUrl());
        if (core == null || host == null) return;
        if (HideStore.Get(host).Count == 0) { StatusText.Text = "このサイトに保存された非表示設定はありません"; return; }
        HideStore.Clear(host);
        core.Reload();
    }

    private void ViewSource_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        try
        {
            var json = await core.ExecuteScriptAsync("document.documentElement.outerHTML");
            var html = JsonSerializer.Deserialize<string>(json) ?? "";
            new SourceWindow(core.PageUrl(), html) { Owner = this }.Show();
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.ViewMenu.ViewSource_Click", ignoredEx1); }
    }, "MainWindow.ViewSource_Click");

    // ───────── 履歴 メニュー ─────────

    private void ShowHistory_Click(object s, RoutedEventArgs e)
        => new HistoryWindow(url => NavigateTo(url)) { Owner = this }.Show();

    private void ClosedMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        ClosedMenu.Items.Clear();
        if (_closed.Count == 0)
        {
            ClosedMenu.Items.Add(new MenuItem { Header = "(なし)", IsEnabled = false });
            return;
        }
        foreach (var closed in _closed)
        {
            var text = string.IsNullOrWhiteSpace(closed.Title) ? UrlHelper.ToDisplay(closed.Url) : closed.Title;
            if (text.Length > 60) text = text.Substring(0, 60) + "...";
            var mi = new MenuItem { Header = text.Replace("_", "__"), Tag = closed.Url, ToolTip = UrlHelper.ToDisplay(closed.Url) };
            if (SiteIcons.Get(closed.Url) is { } icon)
                mi.Icon = new System.Windows.Controls.Image { Source = icon, Width = 16, Height = 16 };
            mi.Click += (_, _) =>
            {
                _closed.Remove(closed);
                _ = AddTabAsync(closed.Url, restore: closed);
            };
            ClosedMenu.Items.Add(mi);
        }
    }
}
