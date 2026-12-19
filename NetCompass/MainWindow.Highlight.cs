using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

// ページ内ハイライト（選んだ文字に、色付きのマーカーを引く）。
// ページ側は HighlightScript、保存は HighlightStore（メモと同じ仕組み）。リーダーモードの本文にも引ける
public partial class MainWindow
{
    /// <summary>最後に使ったハイライトの色（ページ側から知らされる。「すぐハイライト」と Ctrl+Shift+H で使う）</summary>
    private static string _hlLast = "yellow";

    /// <summary>保存してある「最後に使った色」を読み込む（起動時・ウィンドウを開くとき）</summary>
    private static void LoadLastHighlightColor()
    {
        var c = App.Settings.Data.HighlightLastColor;
        if (c != null && HighlightStore.Colors.Any(x => x.Key == c)) _hlLast = c;
    }

    /// <summary>最後に使った色を覚える（変わったときだけ settings.json に保存）</summary>
    private static void RememberHighlightColor(string color)
    {
        if (_hlLast == color && App.Settings.Data.HighlightLastColor == color) return;
        _hlLast = color;
        App.Settings.Data.HighlightLastColor = color;
        App.Settings.Save();
    }

    /// <summary>ハイライトを使えるページならその保存キー（メモと同じ。Stealth・ポータル・http(s) 以外は null）</summary>
    private string? HighlightKeyFor(BrowserTab tab, CoreWebView2 core) => MemoKeyFor(tab, core);

    /// <summary>保存済みのハイライトをページに表示する（ページを開いたとき・ページ内で URL が変わったとき）</summary>
    private void ApplyHighlights(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            if (tab.WebView.CoreWebView2 != core) return;
            var key = HighlightKeyFor(tab, core);
            if (key == null) return;
            // ハイライトが1つも無く、まだ仕組みも入れていないページには注入しない。
            // ただし「選択したとき色パレットを出す」がオンなら、全ページに入れる（パレットを出すのはページ側のため）
            if (!tab.HighlightLive && HighlightStore.Count(key) == 0 && !App.Settings.Data.HighlightPalette) return;
            tab.HighlightLive = true;
            _ = core.ExecuteScriptAsync(HighlightScript.Apply(key, HighlightStore.Get(key)));
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.Highlight.ApplyHighlights", ignoredEx1); }
    }

    /// <summary>選択中の文字にマーカーを引く。color が null なら最後に使った色。
    /// selectedText は、ページ側で選択範囲が取れないとき（リーダーモードなど）の代わりに、その文字列を探すために渡す</summary>
    private void AddHighlight(BrowserTab tab, CoreWebView2 core, string? color, string? selectedText = null, bool toggle = false)
    {
        var key = HighlightKeyFor(tab, core);
        if (key == null)
        {
            StatusText.Text = IsStealth ? "Stealth ウィンドウではハイライトを使えません" : "このページではハイライトを使えません";
            return;
        }
        if (!toggle && HighlightStore.Count(key) >= HighlightStore.MaxPerPage)   // 解除もあり得る toggle は、上限の判定をページ側に任せる
        {
            StatusText.Text = $"1つのページに引けるハイライトは{HighlightStore.MaxPerPage}個までです";
            return;
        }
        color ??= _hlLast;   // 色の指定が無ければ、最後に使った色（ページをまたいで共通）
        if (selectedText != null && selectedText.Length > 2000) selectedText = selectedText.Substring(0, 2000);
        // メニューが閉じて、ページに操作が戻ってから実行する
        Dispatcher.BeginInvoke(new Action(() => AsyncHandler.Run(async () =>
        {
            if (tab.WebView.CoreWebView2 != core) return;
            try
            {
                tab.HighlightLive = true;
                // リーダーモード中に初めて仕組みを入れたときは、本文を知らせて引き直してもらう
                var sync = tab.ReaderOn ? "window.__ncReader&&window.__ncReader.hl&&window.__ncReader.hl();" : "";
                var r = await core.ExecuteScriptAsync(HighlightScript.Apply(key, HighlightStore.Get(key)) + sync + (toggle ? HighlightScript.Toggle(color, selectedText) : HighlightScript.Add(color, selectedText)));
                StatusText.Text = r switch
                {
                    "\"ok\"" => "ハイライトしました",
                    "\"del\"" => "ハイライトを解除しました",
                    "\"none\"" => "ハイライトする文字を選択してください",
                    "\"long\"" => "選択した範囲が長すぎます（5000文字まで）",
                    "\"max\"" => $"1つのページに引けるハイライトは{HighlightStore.MaxPerPage}個までです",
                    _ => "ハイライトできませんでした",
                };
            }
            catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.Highlight.AddHighlight", ignoredEx2); }
        }, "MainWindow.Highlight.AddHighlight")), DispatcherPriority.Input);
    }

    /// <summary>ハイライト1か所への操作（color：色を変える / del：削除）</summary>
    private static void HighlightCommand(CoreWebView2 core, string id, string name, string? value = null)
    {
        try { _ = core.ExecuteScriptAsync(HighlightScript.Command(id, name, value)); }
        catch (Exception ignoredEx3) { Program.LogIgnored("MainWindow.Highlight.HighlightCommand", ignoredEx3); }
    }

    private void ClearHighlights(BrowserTab tab, CoreWebView2 core)
    {
        var key = HighlightKeyFor(tab, core);
        if (key == null || HighlightStore.Count(key) == 0) { StatusText.Text = "このページにハイライトはありません"; return; }
        if (!RetroMessage.Show(this, "このページのハイライトをすべて削除しますか？", "ハイライト", true)) return;
        HighlightStore.Clear(key);
        _ = core.ExecuteScriptAsync(HighlightScript.Command(null, "delAll"));
        StatusText.Text = "このページのハイライトを削除しました";
    }

    /// <summary>右クリックした位置にあるハイライトを、ページに問い合わせる（無ければ null）。ページが応えないときは待たずに null</summary>
    private static async Task<(string? Id, string? Color)> QueryHighlightHit(CoreWebView2 core)
    {
        var task = core.ExecuteScriptAsync(HighlightScript.Context);
        if (await Task.WhenAny(task, Task.Delay(400)) != task) return (null, null);
        var json = await task;
        if (string.IsNullOrEmpty(json) || json == "null") return (null, null);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return (null, null);
        string? id = root.TryGetProperty("hit", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
        string? color = root.TryGetProperty("color", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        if (id == null || id.Length == 0 || id.Length > 40) return (null, null);
        return (id, color);
    }

    /// <summary>選択した文字の右クリックメニューに出す「ハイライト」。最上段は最後に使った色ですぐ引き、色を変えたいときだけ「色を選ぶ」を開く</summary>
    private void AddHighlightItems(ContextMenu cm, BrowserTab tab, CoreWebView2 core, Action finish, string selectedText)
    {
        var last = HighlightStore.Colors.FirstOrDefault(c => c.Key == _hlLast);
        if (last.Key == null) last = HighlightStore.Colors[0];
        var quick = new MenuItem { Header = MemoSwatch(last.Back, last.Edge, "ハイライト（" + last.Name + "）") };
        quick.Click += (_, _) => { finish(); AddHighlight(tab, core, last.Key, selectedText); };
        cm.Items.Add(quick);
        cm.Items.Add(BuildHighlightMenu(tab, core, finish, selectedText));
    }

    /// <summary>ツール → 選択したとき色パレットを出す（開いているすべてのページに反映する）</summary>
    private void HighlightPalette_Click(object s, RoutedEventArgs e)
    {
        bool on = ((MenuItem)s).IsChecked;
        App.Settings.Data.HighlightPalette = on;
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList())
        {
            w.HighlightPaletteMenu.IsChecked = on;
            foreach (var t in w._tabs.ToList())
            {
                try
                {
                    var tcore = t.WebView.CoreWebView2;
                    if (tcore == null) continue;
                    if (on && !t.HighlightLive) w.ApplyHighlights(t, tcore);   // まだ仕組みを入れていないページには、ここで入れる
                    else _ = tcore.ExecuteScriptAsync(HighlightScript.SetPalette(on));
                }
                catch (Exception ex) { Program.LogIgnored("MainWindow.Highlight.HighlightPalette_Click", ex); }
            }
        }
    }

    /// <summary>色を選んでハイライトするサブメニュー</summary>
    private MenuItem BuildHighlightMenu(BrowserTab tab, CoreWebView2 core, Action finish, string selectedText)
    {
        var root = new MenuItem { Header = "色を選んでハイライト" };
        foreach (var col in HighlightStore.Colors)
        {
            var key = col.Key;
            var mi = new MenuItem { Header = MemoSwatch(col.Back, col.Edge, col.Name) };
            mi.Click += (_, _) => { finish(); AddHighlight(tab, core, key, selectedText); };
            root.Items.Add(mi);
        }
        return root;
    }

    /// <summary>Alt+H だけを受ける、ごく小さなスクリプトをページの読み込み時に入れる（ハイライトを1つも引いていないページでも Alt+H を使えるように）。
    /// 受け取った側（HighlightShortcut）が、必要になった時点でハイライトの仕組みを入れる</summary>
    private static async Task HookHighlightKeyAsync(CoreWebView2 core)
    {
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                "(function(){if(window!==window.top)return;"
                + "window.addEventListener('keydown',function(e){"
                + "if(e.altKey&&!e.ctrlKey&&!e.shiftKey&&!e.metaKey&&e.code==='KeyH'&&!e.repeat){"
                + "var a=document.activeElement;"
                + "if(a&&(a.isContentEditable||/^(INPUT|TEXTAREA|SELECT)$/.test(a.tagName||'')))return;"
                + "e.preventDefault();e.stopPropagation();"
                + "try{window.chrome.webview.postMessage({t:'hlKey'});}catch(_){}}},true);})();");
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Highlight.HookHighlightKeyAsync", ex); }
    }

    private long _hlKeyTick;

    /// <summary>Alt+H。WPF 側のキー処理とページ側の通知の両方から来ても、1回の押下で1回だけ実行する</summary>
    private void HighlightShortcut()
    {
        long now = Environment.TickCount64;
        if (now - _hlKeyTick < 300) return;
        _hlKeyTick = now;
        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null) return;
        AddHighlight(tab, core, null, null, toggle: true);
    }

    // ツール → 選択した文字をハイライト / このページのハイライトをすべて削除
    private void HighlightSelection_Click(object s, RoutedEventArgs e)
    {
        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null) return;
        AddHighlight(tab, core, null, null, toggle: true);   // 最後に使った色（最初は黄色）。すでにハイライトしてある所なら解除
    }

    private void HighlightClear_Click(object s, RoutedEventArgs e)
    {
        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null) return;
        ClearHighlights(tab, core);
    }
}
