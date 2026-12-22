using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

// タブセット（名前を付けて保存した、タブの組み合わせ）。ツール > タブセット と、ページの右クリック「タブセットに保存」から使う
// 保存するもの: URL・順番・グループ・ピン留め。復元の仕方は前回のタブの復元と同じ（「選ぶまで読み込まない」の設定に従う）
public partial class MainWindow
{
    /// <summary>最後に保存／開いたタブセットの名前（「上書き保存」の対象）</summary>
    private string? _activeTabSet;
    private bool _tabSetBusy;

    private static string Esc(string s) => s.Replace("_", "__");

    private static MenuItem AddItem(ItemCollection items, string header, Action act, bool enabled = true)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        mi.Click += (_, _) => act();
        items.Add(mi);
        return mi;
    }

    // ───────── ツール > タブセット ─────────

    private void TabSetMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, TabSetMenu)) return;
        var items = TabSetMenu.Items;
        items.Clear();
        if (IsStealth)
        {
            AddItem(items, "（Stealth ウィンドウでは使えません）", () => { }, false);
            return;
        }

        var active = _activeTabSet != null ? TabSetStore.Find(_activeTabSet) : null;
        if (active != null)
        {
            AddItem(items, $"「{Esc(active.Name)}」に上書き保存(_O)", () => TabSetOverwrite(active));
            AddItem(items, "現在のタブ構成を別名で保存(_A)...", () => TabSetSaveAs(active.Name + " のコピー"));
        }
        else AddItem(items, "現在のタブ構成をタブセットとして保存(_S)...", () => TabSetSaveAs(""));
        AddItem(items, "URLを指定してタブセットを作成(_N)...", TabSetCreateFromUrls);
        AddItem(items, "タブセットのエクスポート(_X)...", TabSetExport, TabSetStore.Sets.Count > 0);
        AddItem(items, "タブセットのインポート(_I)...", TabSetImport);
        items.Add(new Separator());

        if (TabSetStore.Sets.Count == 0)
        {
            AddItem(items, "（保存したタブセットはありません）", () => { }, false);
            return;
        }
        foreach (var set in TabSetStore.Sets.ToList())
        {
            var sub = new MenuItem { Header = $"{Esc(set.Name)} ({set.Items.Count})" };
            AddItem(sub.Items, "開く（現在のタブと入れ替え）(_O)", () => _ = OpenTabSetAsync(set, true));
            AddItem(sub.Items, "現在のタブに追加して開く(_A)", () => _ = OpenTabSetAsync(set, false));
            sub.Items.Add(new Separator());

            var sites = new MenuItem { Header = "含まれるサイト(_L)", IsEnabled = set.Items.Count > 0 };
            foreach (var it in set.Items.Take(15))
            {
                var url = it.Url;
                var title = it.Title.Length > 0 ? it.Title : UrlHelper.ToDisplay(url);
                var mi = AddItem(sites.Items, Esc(title.Length > 40 ? title[..40] + "…" : title), () => _ = AddTabAsync(url));
                mi.ToolTip = UrlHelper.ToDisplay(url);
                if (SiteIcons.Get(url) is { } icon) mi.Icon = new Image { Source = icon, Width = 14, Height = 14 };
            }
            if (set.Items.Count > 15) AddItem(sites.Items, $"ほか {set.Items.Count - 15} 件", () => { }, false);
            sub.Items.Add(sites);

            AddItem(sub.Items, "名前・サイトの編集(_E)...", () => TabSetEdit(set));
            AddItem(sub.Items, "現在のタブ構成で上書き(_W)", () => TabSetOverwrite(set));
            AddItem(sub.Items, "削除(_D)", () => TabSetDelete(set));
            items.Add(sub);
        }
    }

    // ───────── 保存 ─────────

    /// <summary>いまのタブ構成（URL・順番・グループ・ピン留め）を取り出す。新しいタブ画面などは含めない</summary>
    private (List<TabSetItem> Items, List<SessionGroup> Groups) CaptureTabs()
    {
        var data = new SessionData();   // グループの番号付けは、前回のタブの復元と同じ仕組みを使う
        var items = new List<TabSetItem>();
        foreach (var t in _tabs)
        {
            var url = TabUrl(t);
            if (!TabSetStore.IsSavable(url)) continue;
            SaveGroupInfo(data, t);
            items.Add(new TabSetItem
            {
                Url = url!,
                Title = t.Title.Length > 200 ? t.Title[..200] : t.Title,
                Pinned = t.IsPinned,
                Group = t.IsPinned ? -1 : data.TabGroups[^1],
            });
        }
        foreach (var g in data.Groups) g.Ref = null;   // 保存するのは名前・色・折りたたみだけ
        return (items, data.Groups);
    }

    private void FinishTabSetSave(TabSet? set, bool makeActive)
    {
        if (set == null) { StatusText.Text = $"タブセットは {TabSetStore.MaxSets} 個まで保存できます"; return; }
        if (makeActive) _activeTabSet = set.Name;
        StatusText.Text = $"タブセット「{set.Name}」に {set.Items.Count} 個のタブを保存しました";
    }

    private void TabSetSaveAs(string initialName)
    {
        var (items, groups) = CaptureTabs();
        if (items.Count == 0) { StatusText.Text = "保存できるタブがありません"; return; }
        var dlg = new TabSetEditWindow("タブセットとして保存", initialName, null) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (TabSetStore.Find(dlg.SetName) != null &&
            !RetroMessage.Show(this, $"タブセット「{dlg.SetName}」はすでにあります。現在のタブ構成で上書きしますか？", "タブセット", true)) return;
        FinishTabSetSave(TabSetStore.Upsert(dlg.SetName, items, groups), true);
    }

    private void TabSetOverwrite(TabSet set)
    {
        var (items, groups) = CaptureTabs();
        if (items.Count == 0) { StatusText.Text = "保存できるタブがありません"; return; }
        if (!RetroMessage.Show(this, $"タブセット「{set.Name}」を、現在のタブ構成（{items.Count} 個）で上書きしますか？", "タブセット", true)) return;
        FinishTabSetSave(TabSetStore.Upsert(set.Name, items, groups), true);
    }

    private void TabSetCreateFromUrls()
    {
        var dlg = new TabSetEditWindow("URLを指定してタブセットを作成", "", Array.Empty<string>()) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (dlg.Urls.Count == 0) { RetroMessage.Show(this, "開けるURLが入力されていません。", "タブセット"); return; }
        if (TabSetStore.Find(dlg.SetName) != null &&
            !RetroMessage.Show(this, $"タブセット「{dlg.SetName}」はすでにあります。入力した内容で置き換えますか？", "タブセット", true)) return;
        var items = dlg.Urls.Select(u => new TabSetItem { Url = u, Title = UrlHelper.ToDisplay(u) }).ToList();
        FinishTabSetSave(TabSetStore.Upsert(dlg.SetName, items, new()), false);
    }

    private void TabSetEdit(TabSet set)
    {
        var dlg = new TabSetEditWindow("タブセットの編集", set.Name, set.Items.Select(i => i.Url)) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (dlg.Urls.Count == 0) { RetroMessage.Show(this, "開けるURLが入力されていません。", "タブセット"); return; }
        var oldName = set.Name;
        if (!TabSetStore.Rename(set, dlg.SetName))
        {
            RetroMessage.Show(this, $"「{dlg.SetName}」という名前のタブセットはすでにあります。", "タブセット");
            return;
        }
        var old = set.Items;   // 残ったサイトのピン留め・グループは引き継ぐ
        set.Items = dlg.Urls.Take(TabSetStore.MaxItems)
            .Select(u => old.FirstOrDefault(o => string.Equals(o.Url, u, StringComparison.OrdinalIgnoreCase))
                         ?? new TabSetItem { Url = u, Title = UrlHelper.ToDisplay(u) })
            .ToList();
        set.Updated = DateTime.Now;
        set.Compact();
        TabSetStore.Save();
        if (string.Equals(_activeTabSet, oldName, StringComparison.CurrentCultureIgnoreCase)) _activeTabSet = set.Name;
        if (string.Equals(App.Settings.Data.StartupTabSet, oldName, StringComparison.CurrentCultureIgnoreCase))
        {
            App.Settings.Data.StartupTabSet = set.Name;   // 起動時に開くタブセットの名前を変えたときは、設定も追従させる
            App.Settings.Save();
        }
        StatusText.Text = $"タブセット「{set.Name}」を更新しました";
    }

    private void TabSetDelete(TabSet set)
    {
        if (!RetroMessage.Show(this, $"タブセット「{set.Name}」を削除しますか？", "タブセット", true)) return;
        TabSetStore.Delete(set);
        if (string.Equals(App.Settings.Data.StartupTabSet, set.Name, StringComparison.CurrentCultureIgnoreCase))
        {
            App.Settings.Data.StartupTabSet = "";
            App.Settings.Save();
        }
        if (string.Equals(_activeTabSet, set.Name, StringComparison.CurrentCultureIgnoreCase)) _activeTabSet = null;
        StatusText.Text = $"タブセット「{set.Name}」を削除しました";
    }

    // ───────── 復元 ─────────

    /// <summary>
    /// タブセットを開く。replace=true は、いまのタブをすべて閉じて入れ替える（先に新しいタブを開いてから閉じるので、ウィンドウは閉じない。
    /// 閉じたタブは「閉じたタブを開く」で戻せる）。false は、いまのタブの右端に追加する
    /// </summary>
    /// <summary>
    /// タブセットを開く。replace=true なら、いま開いているタブを閉じて入れ替える。開いたら true。
    /// 途中でエラーが起きても、メニューから呼ばれたときに黙って消えないよう、ここで知らせる
    /// </summary>
    private async Task<bool> OpenTabSetAsync(TabSet set, bool replace, bool keepAllUrls = false, bool skipOpenPinned = false)
    {
        try { return await OpenTabSetCoreAsync(set, replace, keepAllUrls, skipOpenPinned); }
        catch (Exception ex)
        {
            Program.Report("タブセットを開けませんでした", ex);
            return false;
        }
    }

    /// <param name="keepAllUrls">
    /// true のときは、URLの種類で除外しない（セッションのバックアップから開くとき用。about: や edge://、新しいタブのポータルも、
    /// 前回のタブの復元と同じように開く）。false のときは、タブセットに入れられるURL（http / https / file / ftp）だけを開く
    /// </param>
    /// <param name="skipOpenPinned">起動時用。タブセットのピン留めのうち、ピン留めタブとして復元済みのものは開かない</param>
    private async Task<bool> OpenTabSetCoreAsync(TabSet set, bool replace, bool keepAllUrls, bool skipOpenPinned)
    {
        if (IsStealth || _tabSetBusy || _restoring) return false;
        var items = set.Items.Where(i => keepAllUrls ? !string.IsNullOrEmpty(i.Url) : TabSetStore.IsSavable(i.Url)).ToList();
        if (items.Count == 0) { RetroMessage.Show(this, "このタブセットには、開けるサイトがありません。", "タブセット"); return false; }
        if (skipOpenPinned)
        {
            var pinned = _tabs.Where(t => t.IsPinned).ToList();
            // 復元した1つのタブは、タブセットの1項目とだけ対応させる
            items.RemoveAll(i =>
            {
                if (!i.Pinned) return false;
                var match = pinned.FirstOrDefault(t => t.PinSetUrl == i.Url || TabUrl(t) == i.Url);
                if (match == null) return false;
                match.PinSetUrl = i.Url;
                pinned.Remove(match);
                return true;
            });
            if (items.Count == 0) { _activeTabSet = set.Name; return true; }   // すべて復元済み
        }
        var old = _tabs.ToList();
        if (replace && old.Count > 0 &&
            !RetroMessage.Show(this, $"現在の {old.Count} 個のタブを閉じて、タブセット「{set.Name}」（{items.Count} 個）を開きますか？", "タブセット", true)) return false;
        if (replace && old.Count > 0) SessionBackup.SnapshotNow();   // 入れ替える前のタブも、残しておく（確認のあとに残す）

        _tabSetBusy = true;
        _restoring = true;   // 開いている間は、途中の状態を前回のタブとして保存しない
        var created = new List<(TabSetItem Item, BrowserTab Tab)>();
        int failed = 0;
        Exception? firstError = null;
        try
        {
            bool lazy = App.Settings.Data.LazyRestore;
            for (int i = 0; i < items.Count; i++)
            {
                // 増えたタブを「追加前にあったタブとの差」で見つける（末尾に入る前提にしない）
                var known = new HashSet<BrowserTab>(_tabs);
                Task? task = null;
                if (lazy && i != 0) AddSleepingTab(items[i].Url, items[i].Title);
                else task = AddTabAsync(items[i].Url);   // 最初の await まででタブは一覧に入る
                var tab = _tabs.FirstOrDefault(t => !known.Contains(t));
                if (tab != null) created.Add((items[i], tab));
                if (task == null) continue;
                try { await task; }
                catch (Exception ex) { failed++; firstError ??= ex; }   // 1つ失敗しても、残りは開く
                if (_windowClosed) return false;
            }
            if (_windowClosed) return false;

            var groups = set.Groups.Select(g => new TabGroup { Name = g.Name, Color = g.Color, Collapsed = g.Collapsed }).ToList();
            foreach (var (it, tab) in created)
            {
                if (!_tabs.Contains(tab)) continue;
                if (it.Protected) tab.IsProtected = true;   // 保護を先に入れてからピン留め（解除時に元へ戻せるように。前回のタブの復元と同じ順）
                if (it.Pinned) { tab.IsPinned = true; tab.PinSetUrl = it.Url; }
                else if (it.Group >= 0 && it.Group < groups.Count) tab.Group = groups[it.Group];
            }

            // 1つも開けなかったときは、いまのタブを閉じない（入れ替えで何も無くならないように）
            if (replace && created.Count > failed)
                foreach (var t in old)
                {
                    if (!_tabs.Contains(t)) continue;
                    t.IsPinned = false;      // ピン留め・保護されたタブも閉じる（確認ずみ）
                    t.IsProtected = false;
                    CloseTab(t);
                }

            NormalizePinnedOrder();
            NormalizeGroupOrder();
            RefreshGroups();
            var first = created.Select(c => c.Tab).FirstOrDefault(t => _tabs.Contains(t));
            if (first != null) Select(first);
        }
        finally
        {
            _restoring = false;
            _tabSetBusy = false;
        }
        if (_windowClosed) return false;
        _activeTabSet = set.Name;
        SaveSession();
        StatusText.Text = $"タブセット「{set.Name}」を開きました（{created.Count - failed} 個）";
        if (failed > 0) Program.Report($"タブセットの {failed} 個のタブを開けませんでした", firstError);
        return created.Count > failed;
    }

    /// <summary>新しいタブのポータルページに並べたタブセットを開く（追加して開き、開いた元のポータルのタブは閉じる）</summary>
    private async Task OpenTabSetFromPortalAsync(BrowserTab portalTab, string name)
    {
        var set = TabSetStore.Find(name);
        if (set == null || IsStealth) return;
        if (await OpenTabSetAsync(set, false) && _tabs.Contains(portalTab) && portalTab.ShowingPortal && !portalTab.IsPinned && _tabs.Count > 1)
            CloseTab(portalTab);
    }

    // ───────── エクスポート／インポート・お気に入りフォルダー ─────────

    private void TabSetExport()
    {
        if (TabSetStore.Sets.Count == 0) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "タブセットのエクスポート",
            Filter = "NetCompass タブセット (*.json)|*.json",
            FileName = "NetCompass-tabsets.json",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            TabSetStore.Export(dlg.FileName);
            StatusText.Text = $"タブセット {TabSetStore.Sets.Count} 個を書き出しました";
        }
        catch (Exception ex) { RetroMessage.Show(this, "書き出せませんでした。\n" + ex.Message, "タブセット"); }
    }

    private void TabSetImport()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "タブセットのインポート",
            Filter = "NetCompass タブセット (*.json)|*.json|すべてのファイル (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        var r = TabSetStore.Import(dlg.FileName);
        if (r == null) { RetroMessage.Show(this, "タブセットのファイルとして読み込めませんでした。", "タブセット"); return; }
        StatusText.Text = r.Value.Added == 0
            ? "追加できるタブセットがありませんでした"
            : $"タブセットを {r.Value.Added} 個読み込みました" + (r.Value.Renamed > 0 ? $"（同じ名前の {r.Value.Renamed} 個は、名前に番号を付けました）" : "");
    }

    /// <summary>お気に入りのフォルダー（入れ子の中も含む）を、タブセットとして保存する</summary>
    private void SaveFolderAsTabSet(string folder)
    {
        var items = App.Favorites.ItemsUnder(folder)
            .Where(f => TabSetStore.IsSavable(f.Url)).DistinctBy(f => f.Url).Take(TabSetStore.MaxItems)
            .Select(f => new TabSetItem { Url = f.Url, Title = f.Title.Length > 200 ? f.Title[..200] : f.Title }).ToList();
        if (items.Count == 0) { StatusText.Text = "このフォルダーには、タブセットに入れられるサイトがありません"; return; }
        var dlg = new TabSetEditWindow("フォルダーをタブセットとして保存", FavPath.NameOf(folder), null) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (TabSetStore.Find(dlg.SetName) != null &&
            !RetroMessage.Show(this, $"タブセット「{dlg.SetName}」はすでにあります。フォルダーの内容で置き換えますか？", "タブセット", true)) return;
        FinishTabSetSave(TabSetStore.Upsert(dlg.SetName, items, new()), false);
    }

    // ───────── ページの右クリック「タブセットに保存」 ─────────

    /// <summary>右クリックメニューに出す「タブセットに保存」（既存のタブセット、または新しいタブセットへ、このページを追加する）</summary>
    internal MenuItem BuildSaveToTabSetMenu(BrowserTab tab, CoreWebView2 core, Action finish)
    {
        var root = new MenuItem { Header = "タブセットに保存" };
        foreach (var set in TabSetStore.Sets.ToList())
        {
            var mi = new MenuItem { Header = $"{Esc(set.Name)} ({set.Items.Count})" };
            mi.Click += (_, _) =>
            {
                var url = core.PageUrl(); var title = tab.Title;
                finish();
                AddPageToTabSet(set, url, title);
            };
            root.Items.Add(mi);
        }
        if (root.Items.Count > 0) root.Items.Add(new Separator());
        var nw = new MenuItem { Header = "新しいタブセット..." };
        nw.Click += (_, _) =>
        {
            var url = core.PageUrl(); var title = tab.Title;
            finish();
            NewTabSetWithPage(url, title);
        };
        root.Items.Add(nw);
        return root;
    }

    private void AddPageToTabSet(TabSet set, string url, string title)
    {
        if (!TabSetStore.IsSavable(url)) { StatusText.Text = "このページは、タブセットに保存できません"; return; }
        if (set.Items.Count >= TabSetStore.MaxItems) { StatusText.Text = $"タブセット「{set.Name}」はいっぱいです（{TabSetStore.MaxItems} 個まで）"; return; }
        StatusText.Text = TabSetStore.AddPage(set, url, title)
            ? $"タブセット「{set.Name}」に追加しました"
            : $"このページは、タブセット「{set.Name}」にすでに入っています";
    }

    private void NewTabSetWithPage(string url, string title)
    {
        var dlg = new TabSetEditWindow("新しいタブセットに保存", "", null) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        // 入力した名前のタブセットがすでにあれば、そこに追加する
        var set = TabSetStore.Find(dlg.SetName) ?? TabSetStore.Upsert(dlg.SetName, new(), new());
        if (set == null) { StatusText.Text = $"タブセットは {TabSetStore.MaxSets} 個まで保存できます"; return; }
        AddPageToTabSet(set, url, title);
    }
}
