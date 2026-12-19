using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 小さな機能追加（v1.10.0） ─────────
    // ① 他のタブをミュート ② 現在のページをホームページに設定 ③ すべてのタブをお気に入りの新しいフォルダーへ
    // ④ 選択した文字の文字数表示 ⑤ ステータスバー（広告ブロックの状態・拡大率の右クリックリセット）

    // ① 他のタブをミュート：右クリックしたタブ以外を、まとめてミュートする（もとに戻すときは、各タブのミュートを解除）
    private void TabMuteOthers_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab != null) MuteOtherTabs(tab);
    }

    private void MuteOtherTabs(BrowserTab keep)
    {
        int n = 0;
        foreach (var t in _tabs.ToList())
        {
            if (ReferenceEquals(t, keep) || t.IsMuted) continue;
            t.IsMuted = true;   // 休止中のタブでも覚えておく（再開したときに反映される）
            try { var core = t.WebView.CoreWebView2; if (core != null) core.IsMuted = true; }
            catch (Exception ex) { Program.LogIgnored("MainWindow.SmallFeatures.MuteOtherTabs", ex); }
            n++;
        }
        StatusText.Text = n > 0 ? "他の " + n + " 個のタブをミュートしました" : "他にミュートするタブはありません";
    }

    private static bool IsHttpAddress(string? url)
        => !string.IsNullOrWhiteSpace(url)
           && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    // ② 現在のページをホームページに設定（http / https のページだけ。Stealth ウィンドウでは設定に残さないため使えない）
    private void SetHomeToCurrent_Click(object s, RoutedEventArgs e)
    {
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウでは、ホームページを設定できません"; return; }
        var url = _current == null ? null : TabAddress(_current);
        if (!IsHttpAddress(url)) { StatusText.Text = "このページはホームページに設定できません（http / https のページだけ設定できます）"; return; }
        App.Settings.Data.HomeUrl = url!;
        App.Settings.Save();
        StatusText.Text = "ホームページに設定しました: " + UrlHelper.ToDisplay(url!);
    }

    // ③ すべてのタブをお気に入りに追加（Ctrl+Alt+D）：「2026-12-18のタブ」のような新しいフォルダーを作って入れる
    private void AddAllTabsToFavorites_Click(object s, RoutedEventArgs e)
    {
        var items = new List<(BrowserTab Tab, string Url)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tab in _tabs.ToList())
        {
            var url = TabAddress(tab);
            if (!IsHttpAddress(url) || !seen.Add(url!)) continue;   // 同じアドレスは1つだけ
            items.Add((tab, url!));
        }
        if (items.Count == 0) { StatusText.Text = "お気に入りに追加できるタブがありません（http / https のページだけ追加できます）"; return; }

        var baseName = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "のタブ";
        string? folder = null;
        for (int i = 1; i < 100 && folder == null; i++)   // 同じ名前があるときは「(2)」「(3)」…を付ける
            folder = App.Favorites.AddFolder(null, i == 1 ? baseName : baseName + " (" + i + ")");
        if (folder == null) { StatusText.Text = "お気に入りのフォルダーを作れませんでした"; return; }

        foreach (var (tab, url) in items)
            App.Favorites.Add(tab.Title, url, tab.Favicon, folder);
        StatusText.Text = items.Count + " 個のタブを、お気に入りのフォルダー「" + FavPath.NameOf(folder) + "」に追加しました";
    }

    // ④ 選択した文字の文字数（右クリックメニューに薄く出す）
    private static string SelectionCountLabel(string text)
    {
        int all = 0, visible = 0;
        var en = StringInfo.GetTextElementEnumerator(text);
        while (en.MoveNext())
        {
            all++;
            if (!string.IsNullOrWhiteSpace((string)en.Current)) visible++;
        }
        return visible == all
            ? "選択中: " + all + " 文字"
            : "選択中: " + all + " 文字（空白・改行を除くと " + visible + " 文字）";
    }

    // ⑤ 広告ブロックのメニュー表示の更新と、ステータスバーの拡大率の右クリックで100%
    private void UpdateAdBlockStatus()
    {
        bool on = App.Settings.Data.BlockAds;
        AdBlockMenu.IsChecked = on;
    }

    private void ZoomStatus_RightClick(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        SetZoomByUser(1.0);
        e.Handled = true;
    }
}
