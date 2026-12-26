using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

// ───────── ウォッチ（ページの一部を選んで、変わったら通知する） ─────────
// 場所選びは「選択して要素を非表示」と同じ作りの選択UI（WatchScript.Pick）。選ぶと、名前と確認間隔を決める画面が開く。
// 確認そのものは WatchService が、タブとは別の小さな WebView2 でバックグラウンドで行う。
public partial class MainWindow
{
    private static WatchWindow? _watchWindow;
    private BrowserTab? _watchPickTab;   // 「ウォッチする場所を選ぶ」モード中のタブ（本人が始めたときだけ通知を受ける）

    private void WatchPick_Click(object s, RoutedEventArgs e) => StartWatchPick(_current);

    /// <summary>ページ上でウォッチする場所を選ぶモードを始める（もう一度実行すると終わる）</summary>
    internal void StartWatchPick(BrowserTab? tab)
    {
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null || tab.ShowingPortal) return;
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウではウォッチを使えません"; return; }
        if (!WatchStore.IsWatchableUrl(core.PageUrl())) { StatusText.Text = "http / https のページだけウォッチできます"; return; }
        if (WatchStore.Count >= WatchStore.MaxItems)
        {
            RetroMessage.Show(this, $"ウォッチは {WatchStore.MaxItems} 件までです。一覧から不要なものを削除してください。", "ウォッチ");
            return;
        }
        _watchPickTab = tab;
        _ = IsoWorld.EvalAsync(core, WatchScript.Pick());   // ページのスクリプトが偽の通知を送れないように、隔離環境で動かす
        tab.WebView.Focus();   // メニューから開始するとフォーカスがページに無く、Esc がページに届かないため
    }

    private void WatchPage_Click(object s, RoutedEventArgs e) => StartWatchPage(_current);

    /// <summary>ページ全体をウォッチする（場所は選ばず、ページ全体の文字を監視する）。名前と確認間隔を決める画面が開く</summary>
    internal void StartWatchPage(BrowserTab? tab) => AsyncHandler.Run(async () =>
    {
        try
        {
            if (tab == null) { StatusText.Text = "ウォッチするページを開いてください"; return; }
            var core = tab.WebView.CoreWebView2;
            if (core == null) { StatusText.Text = "ページの読み込みが終わってから実行してください"; return; }
            if (tab.ShowingPortal) { StatusText.Text = "新しいタブの画面はウォッチできません"; return; }
            if (IsStealth) { StatusText.Text = "Stealth ウィンドウではウォッチを使えません"; return; }
            var url = core.PageUrl();
            if (!WatchStore.IsWatchableUrl(url)) { StatusText.Text = "http / https のページだけウォッチできます"; return; }
            if (WatchStore.Count >= WatchStore.MaxItems)
            {
                RetroMessage.Show(this, $"ウォッチは {WatchStore.MaxItems} 件までです。一覧から不要なものを削除してください。", "ウォッチ");
                return;
            }
            var title = core.DocumentTitle ?? "";
            var text = WatchService.ParseExtract(await core.ExecuteScriptAsync(WatchScript.Extract(WatchStore.PageSelector)));
            if (text == null) { StatusText.Text = "ページの文字を取得できませんでした"; return; }
            OnWatchPicked(url, WatchStore.PageSelector, text, title);
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.Watch.StartWatchPage", ex);
            StatusText.Text = "このページをウォッチできませんでした。ページの読み込み状態を確認してください";
        }
    }, "MainWindow.StartWatchPage");

    /// <summary>ページの場所選びからの通知（選んだ／やめた）を受ける。WireCore から呼ばれる</summary>
    private void OnWatchMessage(BrowserTab tab, CoreWebView2 core, string? source, System.Text.Json.JsonElement root)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("t", out var tp)) return;
        var t = tp.GetString();
        if (t == "watchEnd") { if (_watchPickTab == tab) _watchPickTab = null; return; }
        if (t != "watchPick" || _watchPickTab != tab) return;   // 自分で始めたときの通知だけ受け付ける
        _watchPickTab = null;
        var host = HideHost(source);
        if (host == null || host != HideHost(core.PageUrl())) return;
        var sel = root.TryGetProperty("sel", out var sp) ? sp.GetString() ?? "" : "";
        var text = root.TryGetProperty("text", out var xp) ? xp.GetString() ?? "" : "";
        var title = root.TryGetProperty("title", out var tl) ? tl.GetString() ?? "" : "";
        var url = core.PageUrl();
        Dispatcher.BeginInvoke(new Action(() => OnWatchPicked(url, sel, text, title)));
    }

    private void OnWatchPicked(string url, string sel, string text, string title)
    {
        if (sel.Length == 0 || IsStealth) return;
        title = title.Trim();
        if (title.Length > 60) title = title.Substring(0, 60);
        var label = title.Length > 0 ? title : UrlHelper.ToDisplay(url);
        var caption = WatchStore.IsPageSelector(sel) ? "ウォッチを追加（ページ全体）" : "ウォッチを追加";
        var dlg = new WatchAddWindow(caption, UrlHelper.ToDisplay(url), label, 30, text, WatchStore.IsPageSelector(sel)) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        // 基準の値は、ここ（タブ）の文字ではなく、背景の確認が最初に取った値にする。タブは、翻訳・ハイライト・非表示・画面の幅などで
        // 文字が背景の確認と違って見えることがあり、そのまま基準にすると、最初の確認で「変化」と誤って通知されるため
        var item = WatchStore.Add(url, sel, dlg.ResultLabel, dlg.ResultInterval, null, dlg.ResultCondition, dlg.ResultConditionValue, dlg.ResultConditionValue2);
        if (item == null)
        {
            RetroMessage.Show(this, $"ウォッチを追加できませんでした（{WatchStore.MaxItems} 件まで）。", "ウォッチ");
            return;
        }
        StatusText.Text = $"ウォッチを追加しました: {item.Label}（{WatchAddWindow.FormatInterval(item.IntervalMinutes)}）";
        if (App.Settings.Data.WatchEnabled) WatchService.CheckNow(new[] { item.Id });   // 基準になる最初の値を、すぐ取る
        if (!App.Settings.Data.WatchEnabled) StatusText.Text += "　※バックグラウンドの確認がオフです（ウォッチの一覧でオンにできます）";
    }

    private void WatchList_Click(object s, RoutedEventArgs e) => ShowWatchList();

    // ツール > ウォッチの通知履歴 / ウォッチの通知先の設定（仕組みは WatchNotifier.cs・WatchNotifyLog.cs）
    private void WatchNotifyLog_Click(object s, RoutedEventArgs e)
    {
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウではウォッチを使えません"; return; }
        SubWindow.Open(new WatchNotifyLogWindow { Owner = this });
    }

    private void WatchNotifySettings_Click(object s, RoutedEventArgs e)
    {
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウではウォッチを使えません"; return; }
        SubWindow.Open(new WatchNotifySettingsWindow { Owner = this });
    }

    internal void ShowWatchList()
    {
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウではウォッチを使えません"; return; }
        if (_watchWindow != null)
        {
            if (_watchWindow.WindowState == WindowState.Minimized) _watchWindow.WindowState = WindowState.Normal;
            _watchWindow.Activate();
            return;
        }
        _watchWindow = new WatchWindow(OpenWatchPage, OpenWatchMiniView) { Owner = this };
        _watchWindow.Closed += (_, _) => _watchWindow = null;
        _watchWindow.Show();
    }

    /// <summary>通知・一覧から、ページを新しいタブで開く</summary>
    internal static void OpenWatchPage(string url)
    {
        if (App.IsResident || !HasRealWindow())
        {
            // ウィンドウが1つも無いとき（通知領域に残っているとき、MiniView だけが開いているとき）は、ふつうに開いて前回のタブを復元し、そのあとでこのページを開く
            App.OpenExternal(new List<string> { url });
            return;
        }
        var w = ReturnTarget(false);
        w.OpenInNewTab(url);
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    /// <summary>通知・一覧から、ウォッチを MiniView の「ウォッチ専用の小窓」として開く</summary>
    internal static void OpenWatchMiniView(string id)
    {
        if (MiniViewWindow.ActivateWatch(id)) return;   // すでに開いていれば、それを前に出す
        // ふつうのウィンドウがあればそこでタブを作って MiniView にする。無いとき（通知領域に残っているときなど）は、
        // 画面に出ない入れ物のウィンドウでタブを作り、MiniView だけを見せる（本体のウィンドウは開かない）
        var host = PickWatchHost();
        if (host.IsLoaded) host.OpenWatchMiniViewCore(id);
        else   // 開いたばかりの入れ物のウィンドウは、表示が落ち着いてからタブを作る
            Application.Current.Dispatcher.BeginInvoke(new Action(() => host.OpenWatchMiniViewCore(id)),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    // ───────── MiniView だけを見せるための、画面に出ない入れ物のウィンドウ ─────────
    // MiniView にするタブは、いったんどれかの NetCompass のウィンドウの中で作る必要がある。
    // 本体のウィンドウが無いときは、画面の外に置いた、タスクバーにも出ないウィンドウを入れ物にする。
    // 「元に戻す」を押したときだけ、そのウィンドウを普通の位置に出す。MiniView を閉じて入れ物が空になったら、入れ物も閉じる

    private static MainWindow? _hiddenHost;
    /// <summary>画面に出さない入れ物のウィンドウ（MiniView のタブを作るためだけに開いている）</summary>
    internal bool IsHiddenHost { get; private set; }

    private static bool HasRealWindow() =>
        Application.Current.Windows.OfType<MainWindow>().Any(w => !w.IsStealth && w.IsLoaded && !w.IsHiddenHost);

    private static MainWindow PickWatchHost()
    {
        var real = _activationOrder.Where(w => !w.IsStealth && w.IsLoaded && !w.IsHiddenHost).ToList();
        var w = real.FirstOrDefault(x => x.IsActive) ?? real.LastOrDefault();
        return w ?? GetHiddenHost();
    }

    /// <summary>アプリ（PWA）のダウンロード・権限確認を受け持つウィンドウ（本体が無ければ、画面に出ない入れ物）。
    /// 使い終わったら CloseHiddenHostIfIdle を呼ぶ</summary>
    internal static MainWindow ServiceHost() => PickWatchHost();

    private static MainWindow GetHiddenHost()
    {
        if (_hiddenHost is { IsHiddenHost: true } h0) return h0;
        var h = new MainWindow(false, null, empty: true) { IsHiddenHost = true };
        h.WindowStartupLocation = WindowStartupLocation.Manual;
        h.WindowState = WindowState.Normal;
        h.ShowInTaskbar = false;
        h.ShowActivated = false;
        h.Left = -32000; h.Top = -32000;
        h.Closed += (_, _) => { if (_hiddenHost == h) _hiddenHost = null; };
        _hiddenHost = h;
        h.Show();
        return h;
    }

    /// <summary>入れ物のウィンドウを、ふつうのウィンドウとして画面に出す（MiniView を「元に戻す」とき）</summary>
    internal void RevealHiddenHost()
    {
        if (!IsHiddenHost) return;
        IsHiddenHost = false;
        if (_hiddenHost == this) _hiddenHost = null;
        ShowInTaskbar = true;
        LoadWindowBounds(force: true);   // 画面の外（-32000）に置いていたので、必ず画面の中へ移す（static のフラグは入れ物の作成時に使い切られている）
        Activate();
    }

    /// <summary>MiniView が閉じたあと、入れ物のウィンドウが空で、MiniView も残っていなければ閉じる</summary>
    internal static void CloseHiddenHostIfIdle()
    {
        var h = _hiddenHost;
        if (h == null || !h.IsHiddenHost) return;
        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (h.IsHiddenHost && h._tabs.Count == 0 && h._parked.Count == 0 && MiniViewWindow.OpenCount == 0) h.Close();   // ダウンロード待ちで預かっている WebView2 があるうちは閉じない
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OpenWatchMiniViewCore(string id) => AsyncHandler.Run(async () =>
    {
        try
        {
            if (MiniViewWindow.ActivateWatch(id)) return;   // すでに開いていれば、それを前に出す
            var item = WatchStore.Get(id);
            if (item == null) return;
            var before = _tabs.ToHashSet();
            await AddTabAsync(item.Url);
            var tab = _tabs.FirstOrDefault(t => !before.Contains(t));
            if (tab == null) return;
            if (tab.WebView.CoreWebView2 == null) { StatusText.Text = "MiniView を開けませんでした"; CloseHiddenHostIfIdle(); return; }
            OpenMiniView(tab, id);
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Watch.OpenWatchMiniViewCore", ex); }
    }, "MainWindow.OpenWatchMiniViewCore");
}
