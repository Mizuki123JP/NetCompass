using System.Windows;

namespace NetCompass;

/// <summary>
/// 重複タブの検出と整理。同じアドレスのタブを見つけて、整理画面（DuplicateTabsWindow）で、閉じるタブを選んでもらう。
/// 自動では閉じない。選ぶ → 確認、を経てから閉じる。閉じずに、すでに開いているタブへ切り替えることもできる
/// </summary>
public partial class MainWindow
{
    /// <summary>同じアドレスかどうかを見るための文字。ホスト名の大文字小文字・末尾の「/」の違いは同じとみなす（# 以降は、別のページの可能性があるので、違うものとして扱う）</summary>
    private static string? DuplicateKey(BrowserTab tab)
    {
        var url = TabUrl(tab)?.Trim();
        if (string.IsNullOrEmpty(url) || url == "about:blank" || url == PortalPage.Marker) return null;   // 新しいタブの画面などは、重複として扱わない
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
        {
            var path = u.AbsolutePath.Length > 1 ? u.AbsolutePath.TrimEnd('/') : "";
            return u.Scheme + "://" + u.Authority.ToLowerInvariant() + path + u.Query + u.Fragment;
        }
        return url;
    }

    /// <summary>このウィンドウで、同じアドレスのタブが2つ以上ある組を、開いている順に集める</summary>
    private List<DupGroup> FindDuplicateTabGroups()
    {
        var map = new Dictionary<string, List<BrowserTab>>();
        var order = new List<string>();
        foreach (var t in _tabs)
        {
            var key = DuplicateKey(t);
            if (key == null) continue;
            if (!map.TryGetValue(key, out var list)) { map[key] = list = new List<BrowserTab>(); order.Add(key); }
            list.Add(t);
        }
        return order.Where(k => map[k].Count > 1)
                    .Select(k => new DupGroup(UrlHelper.ToDisplay(TabUrl(map[k][0]) ?? k), map[k]))
                    .ToList();
    }

    private void DuplicateTabs_Click(object s, RoutedEventArgs e) => ShowDuplicateTabs();

    private void ShowDuplicateTabs()
    {
        var groups = FindDuplicateTabGroups();
        if (groups.Count == 0) { StatusText.Text = "重複しているタブはありません"; return; }

        var dlg = new DuplicateTabsWindow(groups, _current) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        if (dlg.SwitchTo != null) { SwitchToTab(dlg.SwitchTo); return; }

        int closed = 0;
        foreach (var t in dlg.ToClose.ToList())
        {
            if (!_tabs.Contains(t) || t.IsProtected) continue;
            if (_tabs.Count <= 1) break;   // 念のため：最後の1つは閉じない
            CloseTab(t);
            closed++;
        }
        StatusText.Text = closed > 0 ? $"重複していたタブを {closed} 個閉じました" : "閉じたタブはありません";
    }

    private void AddDuplicateTabCommand(List<PaletteCommand> acc)
    {
        int groups = FindDuplicateTabGroups().Count;
        acc.Add(NewPaletteCommand(new[] { "タブ" }, "重複タブを整理...", "", groups > 0 ? $"{groups} 組" : "なし", true,
            ShowDuplicateTabs, "duplicate duplicates same url tabs close merge cleanup 重複 同じ"));
    }
}
