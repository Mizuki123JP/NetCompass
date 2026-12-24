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
    // ───────── Webページの右クリックメニュー（オリジナル） ─────────

    /// <summary>ページの右クリックメニュー。mini を渡すと MiniView 用（先頭に「元に戻す」、このウィンドウの表示に依存する項目は出さない）</summary>
    internal void ShowPageContextMenu(BrowserTab tab, CoreWebView2 core, CoreWebView2ContextMenuRequestedEventArgs e, MiniViewWindow? mini) => AsyncHandler.Run(async () =>
    {
        var deferral = e.GetDeferral();
        e.Handled = true;                       // WebView2標準のメニューは出さない
        var t = e.ContextMenuTarget;
        // 右クリックした位置（WebView の左上からの割合）。最初に控える（メニューを出したあとは、マウスが動くため）。
        // e.Location は画面の拡大率（DPI）で単位が食い違うことがあるので、WPF の座標（DIP）から求める。範囲外（キーボードなど）のときだけ e.Location を使う
        double clickFx = -1, clickFy = -1;
        long clickAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();   // 右クリックを受けた時刻（ページ側が控えた「右クリックした要素」と突き合わせる）
        try
        {
            var mp = System.Windows.Input.Mouse.GetPosition(tab.WebView);
            if (tab.WebView.ActualWidth > 0 && tab.WebView.ActualHeight > 0 && mp.X >= 0 && mp.Y >= 0 && mp.X < tab.WebView.ActualWidth && mp.Y < tab.WebView.ActualHeight)
            { clickFx = mp.X / tab.WebView.ActualWidth; clickFy = mp.Y / tab.WebView.ActualHeight; }
        }
        catch (Exception exPos) { Program.LogIgnored("MainWindow.PageContextMenu.ClickPos", exPos); }

        var cm = new ContextMenu
        {
            Style = (Style)FindResource("NcContextMenu"),
            Placement = PlacementMode.MousePoint,
            PlacementTarget = mini != null ? mini : this,
        };

        bool finished = false;
        void Finish(int? commandId = null)
        {
            if (finished) return;
            finished = true;
            if (commandId != null) e.SelectedCommandId = commandId.Value;
            deferral.Complete();
        }
        cm.Closed += (_, _) => Finish();

        void Sep()
        {
            if (cm.Items.Count > 0 && cm.Items[^1] is not Separator) cm.Items.Add(new Separator());
        }
        MenuItem Add(string header, Action act, string gesture = "", bool enabled = true)
        {
            var mi = new MenuItem { Header = System.Text.RegularExpressions.Regex.Replace(header, @"\(_[A-Za-z]\)", ""), InputGestureText = gesture, IsEnabled = enabled };
            mi.Click += (_, _) => { Finish(); act(); };
            cm.Items.Add(mi);
            return mi;
        }
        // WebView2 側の本来の機能（切り取り・貼り付けなど）を、見た目だけオリジナルで呼び出す
        void Native(string header, string gesture, Action? fallback, params string[] names)
        {
            var it = e.MenuItems.FirstOrDefault(m => names.Contains(m.Name));
            if (it != null)
            {
                var mi = new MenuItem { Header = System.Text.RegularExpressions.Regex.Replace(header, @"\(_[A-Za-z]\)", ""), InputGestureText = gesture, IsEnabled = it.IsEnabled };
                var id = it.CommandId;
                mi.Click += (_, _) => Finish(id);
                cm.Items.Add(mi);
            }
            else if (fallback != null) Add(header, fallback, gesture);
        }
        void Script(string js) => _ = core.ExecuteScriptAsync(js);
        // サブメニューの中の項目（押したらメニューを閉じて実行する。アクセスキーの印は付けない）
        void Child(MenuItem parent, string header, Action act, string gesture = "")
        {
            var mi = new MenuItem { Header = System.Text.RegularExpressions.Regex.Replace(header, @"\(_[A-Za-z]\)", ""), InputGestureText = gesture };
            mi.Click += (_, _) => { Finish(); act(); };
            parent.Items.Add(mi);
        }

        // ページ内ハイライト：右クリックした位置にマーカーがあるかを、ページに問い合わせておく（メニューに「色を変える・削除」を出すため）
        var hlKey = mini == null && !t.IsEditable ? HighlightKeyFor(tab, core) : null;   // メニュー項目を出せるページか（仕組みを入れる前でも、選択した文字には「ハイライト」を出す）
        if (mini == null && !t.IsEditable) EnsureMemoLive(tab, core, e.Location);   // メモを貼る位置（右クリックした場所）を覚えさせる
        string? hlHitId = null, hlHitColor = null;
        if (hlKey != null && tab.HighlightLive)   // 仕組みを入れていないページには、ハイライトは無いので問い合わせない
        {
            try { (hlHitId, hlHitColor) = await QueryHighlightHit(core); } catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.PageContextMenu.ShowPageContextMenu", ignoredEx1); }
        }

        // アンカー：右クリックした位置（ほぼ同じ場所）にアンカーがあるかを、ページに問い合わせておく（メニューに「このアンカーを削除」を出すため）
        Anchor? anchorHit = null;
        if (clickFx >= 0)   // 入力欄の上・リーダーモード・MiniView でも、丸のある場所なら出す
            anchorHit = await FindAnchorAtAsync(tab, clickFx, clickFy);

        // ── MiniView ──
        if (mini != null)
        {
            Add("元に戻す(_W)", () => mini.RestoreToMain());
            // ふつうの MiniView だけ：動画プレーヤーだけの表示 ⇄ ページ全体の表示（ウォッチ専用の小窓では出さない）
            if (!mini.IsWatchView)
                Add(mini.IsVideoOnly ? "ページ全体を表示(_J)" : "動画のみ表示(_J)", () => mini.SetVideoOnly(!mini.IsVideoOnly));
            Sep();
            // 【廃止】透明度・クリック透過のメニュー項目（うまく動作しないため無効化）
//            // 透明度（不透明度）
//            var opacityMenu = new MenuItem { Header = "透明度" };
//            foreach (var pct in new[] { 100, 90, 80, 70, 60, 50, 40, 30, 20 })
//            {
//                var p = pct;
//                var mi = new MenuItem { Header = p == 100 ? "不透明（100%）" : $"不透明度 {p}%", IsCheckable = true, IsChecked = mini.OpacityPercent == p };
//                mi.Click += (_, _) => { Finish(); mini.SetOpacityPercent(p); };
//                opacityMenu.Items.Add(mi);
//            }
//            cm.Items.Add(opacityMenu);
//            // クリック透過（オンの間も、タイトルバーの上では操作できる。Ctrl+Alt+T でも切り替えられる）
//            Add(mini.ClickThrough ? "クリック透過をやめる(_T)" : "クリック透過にする(_T)", () => mini.SetClickThrough(!mini.ClickThrough), "Ctrl+Alt+T");
            // 四隅へ配置
            var cornerMenu = new MenuItem { Header = "四隅へ移動" };
            foreach (var (label, corner) in new[]
            {
                ("左上", MiniCorner.TopLeft), ("右上", MiniCorner.TopRight),
                ("左下", MiniCorner.BottomLeft), ("右下", MiniCorner.BottomRight),
            })
            {
                var c = corner;
                var mi = new MenuItem { Header = label };
                mi.Click += (_, _) => { Finish(); mini.SnapToCorner(c); };
                cornerMenu.Items.Add(mi);
            }
            cm.Items.Add(cornerMenu);
            Sep();
            // 要素の非表示（動画の周りの広告・コメント欄などを消して、見たい部分だけを小窓に残す）
            if (!tab.ShowingPortal && tab.ErrorUrl == null)
            {
                Add("選択して要素を非表示(_H)", () => HideElementInMini(tab, core));
                var hideHost = HideHost(core.PageUrl());
                if (hideHost != null)
                    Add("このサイトの非表示設定を解除(_R)", () => HideResetInMini(core, hideHost), "", HideStore.Get(hideHost).Count > 0);
                Sep();
            }
        }

        // ── リンク ──
        if (t.HasLinkUri)
        {
            var uri = t.LinkUri;
            var linkText = (t.LinkText ?? "").Trim();   // メニューを閉じたあとは t を使えないことがあるので、先に取っておく
            // ページから file: などを開かせないように、種類を確かめてから出す
            if (UrlHelper.CanOpenLink(uri, core.PageUrl(), tab.ShowingPortal))
            {
                Add("リンクを開く(_O)", () => core.Navigate(uri));
                Add("新しいタブで開く(_T)", () => _ = AddTabAsync(uri, parent: tab));
                if (UrlHelper.Normalize(uri, App.Settings.SearchTemplate) is { Length: > 0 } miniUri && miniUri.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    && uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    Add("MiniViewで開く(_I)", () => OpenLinkInMiniView(miniUri));   // いくつでも同時に開ける
                if (!IsStealth) Add("Stealth ウィンドウで開く(_S)", () => OpenInStealth(uri));
            }
            Add("リンクのアドレスをコピー(_C)", () => { try { Clipboard.SetText(uri); } catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.PageContextMenu.ShowPageContextMenu", ignoredEx2); } });
            Add("追跡パラメータを除いてコピー(_K)", () => CopyCleanUrl(uri));
            Add("リンクをQRコードで表示(_Q)...", () => ShowQrFor(uri));
            if (ReadingListStore.IsSupported(uri))
                Add("リンクをあとで読む(_L)", () =>
                {
                    var text = linkText.Length > 200 ? linkText.Substring(0, 200) : linkText;
                    StatusText.Text = ReadLaterMessage(App.ReadingList.Add(text, uri));   // タイトルが無ければ、URLで登録（あとで開いたとき本物のタイトルになる）
                });
            Sep();
        }

        // ── 画像・動画・音声 ──
        // ソースのアドレスが取れないメディアでも、メニューは出す（アドレスが要る項目だけ押せなくする）
        if (t.Kind is CoreWebView2ContextMenuTargetKind.Image or CoreWebView2ContextMenuTargetKind.Video or CoreWebView2ContextMenuTargetKind.Audio)
        {
            string? mediaSrc = null;
            if (!(t.HasSourceUri && !string.IsNullOrEmpty(t.SourceUri)))
                mediaSrc = await FindMediaUrlAsync(core, e.Location);   // WebView2 がアドレスを返さないときは、位置から調べる
            AddMediaMenuItems(t, core, mediaSrc,
                (header, act, gesture, enabled) => Add(header, act, gesture, enabled),
                (header, fallback, names) => Native(header, "", fallback, names));
            Sep();
        }

        // ── 入力欄 ──
        if (t.IsEditable)
        {
            Native("元に戻す(_U)", "Ctrl+Z", () => Script("document.execCommand('undo')"), "undo");
            Sep();
            Native("切り取り(_T)", "Ctrl+X", () => Script("document.execCommand('cut')"), "cut");
            Native("コピー(_C)", "Ctrl+C", () => Script("document.execCommand('copy')"), "copy");
            Native("貼り付け(_P)", "Ctrl+V", null, "paste");
            Native("すべて選択(_A)", "Ctrl+A", () => Script("document.execCommand('selectAll')"), "selectAll");
            Sep();
        }
        // ── 選択した文字 ──
        else if (t.HasSelection)
        {
            var text = (t.SelectionText ?? "").Trim();
            Native("コピー(_C)", "Ctrl+C", () => Script("document.execCommand('copy')"), "copy");
            if (text.Length > 0)
            {
                cm.Items.Add(new MenuItem { Header = SelectionCountLabel(text), IsEnabled = false });   // 選択した文字の文字数
                var shown = text.Replace("\r", " ").Replace("\n", " ");
                if (shown.Length > 16) shown = shown.Substring(0, 16) + "...";
                Add("「" + shown + "」を検索(_S)", () =>
                    _ = AddTabAsync(App.Settings.SearchTemplate.Replace("{q}", Uri.EscapeDataString(text)), parent: tab));
                AddTranslateItem(cm, tab, core, (Window?)mini ?? this, () => Finish());   // 翻訳（Stealth・ログイン／入力ページでは出さない／押せない）
            }
            if (hlKey != null) AddHighlightItems(cm, tab, core, () => Finish(), text);   // マーカーを引く（最上段は最後に使った色ですぐ・色を選ぶサブメニューも）
            Sep();
        }

        // ── ハイライト（右クリックした位置にあるマーカー） ──
        if (hlKey != null && hlHitId != null)
        {
            var hlId = hlHitId;
            var hlColorMenu = new MenuItem { Header = "ハイライトの色" };
            foreach (var hcol in HighlightStore.Colors)
            {
                var hk = hcol.Key;
                var hmi = new MenuItem { Header = MemoSwatch(hcol.Back, hcol.Edge, hcol.Name), IsChecked = hcol.Key == hlHitColor };
                hmi.Click += (_, _) => { Finish(); HighlightCommand(core, hlId, "color", hk); };
                hlColorMenu.Items.Add(hmi);
            }
            cm.Items.Add(hlColorMenu);
            Add("このハイライトを削除", () => HighlightCommand(core, hlId, "del"));
            Sep();
        }

        // ── アンカー（右クリックした位置にあるアンカー） ──
        if (anchorHit != null)
        {
            var hitAnchor = anchorHit;
            Add("このアンカーを削除", () => { RemoveAnchorHit(hitAnchor); ApplyAnchors(tab, core); });
            Sep();
        }

        // ── ページ全体 ──
        if (!t.HasLinkUri && !t.IsEditable && !t.HasSelection && t.Kind == CoreWebView2ContextMenuTargetKind.Page)
        {
            Add("戻る(_B)", () => core.GoBack(), "Alt+←", core.CanGoBack);
            Add("進む(_F)", () => core.GoForward(), "Alt+→", core.CanGoForward);
            Add("最新の情報に更新(_R)", () => core.Reload(), "F5");
            Sep();
            if (mini == null && !IsStealth && anchorHit == null && ReadingListStore.IsSupported(core.PageUrl()))   // すでにアンカーのある場所では、重ねて打たない（Alt+K と同じ）
                Add("ここにアンカーを打つ(_K)", () =>
                {
                    if (clickFx < 0)
                    {
                        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(tab.WebView);
                        double height = tab.WebView.ActualHeight * dpi.DpiScaleY, width = tab.WebView.ActualWidth * dpi.DpiScaleX;
                        clickFy = height > 0 ? e.Location.Y / height : 0;
                        clickFx = width > 0 ? e.Location.X / width : 0.5;
                    }
                    AddAnchor(tab, clickFy, clickFx, exact: true, ctxAt: clickAt);   // 右クリックした位置そのもの
                });
            Add("お気に入りに追加(_D)", () => App.Favorites.Add(tab.Title, core.PageUrl(), tab.Favicon), "Ctrl+D");
            if (!IsStealth && TabSetStore.IsSavable(core.PageUrl())) cm.Items.Add(BuildSaveToTabSetMenu(tab, core, () => Finish()));
            if (ReadingListStore.IsSupported(core.PageUrl()))
                Add(App.ReadingList.Contains(core.PageUrl()) ? "あとで読むリストから外す(_L)" : "あとで読む(_L)", () =>
                {
                    if (App.ReadingList.Remove(core.PageUrl())) StatusText.Text = "あとで読むリストから外しました";
                    else StatusText.Text = ReadLaterMessage(App.ReadingList.Add(tab.Title, core.PageUrl()));
                }, "Ctrl+Shift+D");
            if (mini == null) Add("MiniViewで表示(_I)", () => OpenMiniView(tab));
            if (mini == null) Add("MiniViewで再生(_J)", () => OpenMiniViewVideo(tab));
            if (mini == null && !tab.ReaderOn) AddTranslatePageItem(cm, tab, core, () => Finish());   // ページ全体の翻訳（Stealth・ログイン／入力ページでは出さない／押せない）
            if (mini == null)
            {
            // 保存・印刷・書き出し系は、1つのサブメニューにまとめる
            var outMenu = new MenuItem { Header = "保存・印刷・共有" };
            Child(outMenu, "名前を付けて保存...", () => SaveHtml_Click(this, new RoutedEventArgs()), "Ctrl+S");
            Child(outMenu, "印刷...", () => Print_Click(this, new RoutedEventArgs()), "Ctrl+P");
            Child(outMenu, "ページ全体のスクリーンショット...", () => Screenshot_Click(this, new RoutedEventArgs()), "Ctrl+Shift+S");
            Child(outMenu, "このページのURLをQRコードで表示...", () => ShowQrFor(core.PageUrl()));
            cm.Items.Add(outMenu);
            Sep();
            Native("すべて選択(_A)", "Ctrl+A", () => Script("document.execCommand('selectAll')"), "selectAll");
            Add("ページのソースを表示(_V)", () => ViewSource_Click(this, new RoutedEventArgs()), "Ctrl+U");
            Add("選択して要素を非表示(_H)", () => HideElement_Click(this, new RoutedEventArgs()));
            if (!IsStealth && WatchStore.IsWatchableUrl(core.PageUrl()))
            {
                var watchMenu = new MenuItem { Header = "ウォッチ" };
                Child(watchMenu, "ページの一部をウォッチ", () => StartWatchPick(tab));
                Child(watchMenu, "ページ全体をウォッチ", () => StartWatchPage(tab));
                cm.Items.Add(watchMenu);
            }
            }
            else Native("すべて選択(_A)", "Ctrl+A", () => Script("document.execCommand('selectAll')"), "selectAll");
            Sep();
        }

        // ── リーダーモード ──
        if (mini == null && CanRead(tab) && !t.IsEditable)
        {
            Add(tab.ReaderOn ? "リーダーモードを終了(_R)" : "リーダーモードで表示(_R)", () => ToggleReader(tab), "F9");
            Sep();
        }

        // ── ページに貼るメモ・ページ内ハイライト ──
        // 「すべて削除」は、メモとハイライトの両方があるときだけ、1つのサブメニューにまとめる
        var memoKey = MemoKeyFor(tab, core);
        bool memoAdded = false, memoClear = false;
        if (mini == null && memoKey != null && !t.IsEditable && !tab.ReaderOn)
        {
            Add("メモを追加(_M)", () => AddMemo(tab, core, false));
            memoAdded = true;
            memoClear = MemoStore.Count(memoKey) > 0;
        }
        bool hlClear = hlKey != null && HighlightStore.Count(hlKey) > 0;
        if (memoClear && hlClear)
        {
            var clearMenu = new MenuItem { Header = "メモ・ハイライトを削除" };
            Child(clearMenu, "このページのメモをすべて削除", () => ClearMemos(tab, core));
            Child(clearMenu, "このページのハイライトをすべて削除", () => ClearHighlights(tab, core));
            cm.Items.Add(clearMenu);
        }
        else if (memoClear) Add("このページのメモをすべて削除", () => ClearMemos(tab, core));
        else if (hlClear) Add("このページのハイライトをすべて削除", () => ClearHighlights(tab, core));
        if (memoAdded || memoClear || hlClear) Sep();

        // ── ユーザースクリプトのメニュー ──
        // ページ側に登録されたコマンドだけ取得し、実行時も現在のページの登録状態を確認する。
        try
        {
            var registered = await core.ExecuteScriptAsync("(function(){var g=window.__ncUS,r=[];if(!g)return r;Object.keys(g).forEach(function(file){var s=g[file];if(!s||!Array.isArray(s.menus))return;s.menus.forEach(function(m){if(m&&typeof m.caption==='string'&&m.caption.trim())r.push({file:file,id:m.id,caption:m.caption})})});return r})()");
            using var doc = JsonDocument.Parse(registered);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var scriptMenu = new MenuItem { Header = "ユーザースクリプト" };
                var pageUrl = core.PageUrl();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (!item.TryGetProperty("file", out var fp) || fp.ValueKind != JsonValueKind.String ||
                        !item.TryGetProperty("id", out var ip) || !ip.TryGetInt32(out var commandId) ||
                        !item.TryGetProperty("caption", out var cp) || cp.ValueKind != JsonValueKind.String) continue;
                    var file = fp.GetString() ?? "";
                    var caption = cp.GetString() ?? "";
                    if (file.Length == 0 || caption.Trim().Length == 0) continue;
                    var mi = new MenuItem { Header = caption };
                    mi.Click += (_, _) => AsyncHandler.Run(async () =>
                    {
                        Finish();
                        if (!string.Equals(core.PageUrl(), pageUrl, StringComparison.Ordinal))
                        {
                            StatusText.Text = "ページが移動したため、ユーザースクリプトのコマンドを実行できませんでした";
                            return;
                        }
                        try
                        {
                            var js = "(function(){var s=window.__ncUS&&window.__ncUS[" + JsonSerializer.Serialize(file) + "];if(!s||!Array.isArray(s.menus))return false;var m=s.menus.find(function(x){return x.id===" + commandId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "});if(!m||typeof m.run!=='function')return false;try{m.run.call(window);return true}catch(e){console.error('[NetCompass GM_registerMenuCommand]',e);return false}})()";
                            var result = await core.ExecuteScriptAsync(js);
                            StatusText.Text = result == "true" ? "ユーザースクリプトのコマンドを実行しました: " + caption : "コマンドが見つからないか、実行に失敗しました: " + caption;
                        }
                        catch (Exception ex)
                        {
                            Program.LogIgnored("MainWindow.PageContextMenu.UserScriptCommand", ex);
                            StatusText.Text = "ユーザースクリプトのコマンドを実行できませんでした";
                        }
                    }, "MainWindow.PageContextMenu.UserScriptCommand");
                    scriptMenu.Items.Add(mi);
                }
                if (scriptMenu.Items.Count > 0)
                {
                    Sep();
                    cm.Items.Add(scriptMenu);
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.PageContextMenu.UserScriptMenus", ex); }

        Add("開発者ツールで調査(_N)", () => core.OpenDevToolsWindow(), "F12");

        // ── 分割表示（しているときだけ） ──
        if (mini == null && InSplit(tab))
        {
            Sep();
            Add("分割表示を解除", () => ExitSplit(tab));
        }

        cm.IsOpen = true;
    }, "MainWindow.ShowPageContextMenu");
}
