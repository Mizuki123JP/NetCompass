using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 休止タブの履歴保持 ─────────
    // 休止（WebView2 の破棄）をすると、WebView2 の「戻る」の履歴が消える。
    // そこで休止の直前に、ナビゲーション履歴（NavigationHistory）から「戻る」側の URL とタイトルだけを控えておき、
    // 再開したあとも、一覧で確認して、選んだページへ移動できるようにする（完全な復元ではない）。
    //  ・「進む」側の履歴は控えない（進む履歴のあるタブは、自動では休止しない）
    //  ・控えるのはメモリ上だけ（アプリを終了すると消える。セッションには保存しない）
    //  ・「履歴を保存する」設定がオフのときは、控えない
    //  ・見られる場所は2か所: タブの右クリック「休止前の戻る履歴」と、アドレスバー右の履歴ドロップダウン
    //
    // WebView2 のナビゲーション履歴は、このプロジェクトの WebView2 SDK では、すでに「戻る/進む」の履歴ドロップダウンで
    // 使っているのと同じ DevTools Protocol の Page.getNavigationHistory で取得する

    /// <summary>控えておく履歴の最大件数（新しいものを残す）</summary>
    private const int MaxSavedBackHistory = 50;

    /// <summary>メニューやドロップダウンに出す最大件数</summary>
    private const int MaxSavedBackShown = 30;

    /// <summary>
    /// そのタブの「戻る」側の履歴（今のページより前の分）を、古い順で取得する。
    /// 取れなかったとき（時間切れ・エラー）は null。控えられないURL（http/https/file 以外）は含めない
    /// </summary>
    private static async Task<List<SavedHistoryEntry>?> CaptureBackHistoryAsync(CoreWebView2 core)
    {
        try
        {
            var call = core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            if (await Task.WhenAny(call, Task.Delay(800)) != call) return null;
            using var doc = JsonDocument.Parse(await call);
            int cur = doc.RootElement.GetProperty("currentIndex").GetInt32();
            var list = new List<SavedHistoryEntry>();
            int i = 0;
            foreach (var en in doc.RootElement.GetProperty("entries").EnumerateArray())
            {
                if (i >= cur) break;   // 今のページより前だけ
                i++;
                var url = en.GetProperty("url").GetString() ?? "";
                if (!IsRememberableUrl(url)) continue;
                var title = en.TryGetProperty("title", out var tp) ? tp.GetString() ?? "" : "";
                if (list.Count > 0 && list[^1].Url == url) continue;   // 同じURLが続くときは1件に
                list.Add(new SavedHistoryEntry(url, string.IsNullOrWhiteSpace(title) ? UrlHelper.ToDisplay(url) : title.Trim()));
            }
            return list;
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.SleepHistory.CaptureBackHistoryAsync", ex); return null; }
    }

    private static bool IsRememberableUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u)
           && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeFile);

    /// <summary>これまで控えていた履歴（古い）の後ろに、今回取得した履歴を足す（続けて同じURLのものは1件に、多すぎれば古いものから捨てる）</summary>
    private static List<SavedHistoryEntry> MergeBackHistory(List<SavedHistoryEntry> previous, List<SavedHistoryEntry> latest)
    {
        var merged = new List<SavedHistoryEntry>(previous.Count + latest.Count);
        foreach (var e in previous.Concat(latest))
            if (merged.Count == 0 || merged[^1].Url != e.Url) merged.Add(e);
        if (merged.Count > MaxSavedBackHistory) merged.RemoveRange(0, merged.Count - MaxSavedBackHistory);
        return merged;
    }

    /// <summary>控えている休止前の履歴を、すべてのウィンドウのタブから消す（閲覧履歴を削除したときに呼ぶ）</summary>
    internal static void ClearSavedBackHistoryAll()
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>())
        {
            foreach (var t in w._tabs)
            {
                t.SavedBackHistory = new List<SavedHistoryEntry>();
                t.LiveBackHistory = new List<SavedHistoryEntry>();
            }
            foreach (var c in w._closed) c.History = new List<SavedHistoryEntry>();
        }
    }

    /// <summary>
    /// 休止前の履歴の1件へ移動する。選んだ項目より新しい分は捨て、古い分だけを一覧に残す。
    /// 休止中のタブは、そのURLで再開する（選んだときに読み込み直すのと同じ）。表示中のタブは、そのページへ移動する
    /// </summary>
    private void NavigateToSavedHistory(BrowserTab tab, SavedHistoryEntry entry)
    {
        var list = tab.SavedBackHistory;
        int index = list.FindIndex(e => ReferenceEquals(e, entry));
        if (index < 0 || !_tabs.Contains(tab)) return;

        if (tab.IsSleeping)
        {
            tab.SavedBackHistory = list.Take(index).ToList();
            tab.PendingUrl = entry.Url;
            tab.Title = entry.Title;
            tab.Favicon = SiteIcons.Get(entry.Url);
            SaveSession();
            Select(tab);   // 休止中のタブは、選ぶと PendingUrl で読み込み直す
            return;
        }

        var core = tab.WebView.CoreWebView2;
        if (core == null || tab.Initializing) { StatusText.Text = "このタブは準備中です。少し待ってからもう一度お試しください"; return; }
        tab.SavedBackHistory = list.Take(index).ToList();
        if (tab != _current) Select(tab);
        core.Navigate(entry.Url);
    }

    /// <summary>タブの右クリック「休止前の戻る履歴」の中身を作る（控えた履歴が無いときは、項目ごと隠す）</summary>
    private void BuildSleepHistoryMenu(MenuItem root, BrowserTab tab)
    {
        root.Items.Clear();
        var saved = tab.SavedBackHistory;
        if (saved.Count == 0 || IsStealth) { root.Visibility = Visibility.Collapsed; return; }
        root.Visibility = Visibility.Visible;

        // 新しい順（直前のページが先頭）
        foreach (var entry in Enumerable.Reverse(saved).Take(MaxSavedBackShown))
        {
            var e = entry;
            var title = e.Title.Length > 48 ? e.Title[..48] + "…" : e.Title;
            var mi = new MenuItem { Header = Esc(title), ToolTip = e.Url };
            mi.Click += (_, _) => NavigateToSavedHistory(tab, e);
            root.Items.Add(mi);
        }
        if (saved.Count > MaxSavedBackShown)
            AddItem(root.Items, $"（古い {saved.Count - MaxSavedBackShown} 件は省略）", () => { }, false);
        root.Items.Add(new Separator());
        AddItem(root.Items, "休止前の履歴を消去(_C)", () => tab.SavedBackHistory = new List<SavedHistoryEntry>());
    }
}
