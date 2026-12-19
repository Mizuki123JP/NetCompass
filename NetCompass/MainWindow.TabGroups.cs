using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NetCompass;

// タブグループ（複数のタブをまとめて、名前と色を付け、折りたたみ・一括で閉じる）
// 同じグループのタブは、いつもタブバーで隣り合って並ぶ（ピン留めしたタブはグループに入れない）
public partial class MainWindow
{
    private void InitTabGroups() => _tabs.CollectionChanged += (_, _) => RefreshGroups();

    /// <summary>各タブの「グループの先頭か」「折りたたまれて隠れるか」を数え直す</summary>
    private void RefreshGroups()
    {
        // 選択中のタブが折りたたまれたグループに入っているときは展開する（選択中のタブが隠れないように）
        if (_current?.Group is { Collapsed: true } activeGroup) activeGroup.Collapsed = false;

        var counts = new Dictionary<TabGroup, int>();
        for (int i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            var g = t.Group;
            bool first = g != null && (i == 0 || _tabs[i - 1].Group != g);
            if (g != null) counts[g] = counts.GetValueOrDefault(g) + 1;
            t.IsGroupFirst = first;
            t.IsGroupHidden = g != null && g.Collapsed && !first;
            t.IsGroupHeaderCollapsed = first && g!.Collapsed;
        }
        foreach (var kv in counts) kv.Key.Count = kv.Value;
        _tabPanel?.InvalidateMeasure();
    }

    /// <summary>同じグループのタブが必ず隣り合うように並べ直す（グループの最初のタブの位置に集める）</summary>
    private void NormalizeGroupOrder()
    {
        var seen = new HashSet<TabGroup>();
        int i = 0;
        while (i < _tabs.Count)
        {
            var g = _tabs[i].Group;
            if (g == null || !seen.Add(g)) { i++; continue; }
            int insertAt = i + 1;
            for (int j = i + 1; j < _tabs.Count; j++)
            {
                if (_tabs[j].Group == g)
                {
                    if (j != insertAt) _tabs.Move(j, insertAt);
                    insertAt++;
                }
            }
            i = insertAt;
        }
    }

    private IEnumerable<TabGroup> CurrentGroups() => _tabs.Where(t => t.Group != null).Select(t => t.Group!).Distinct();

    /// <summary>タブを閉じた／外したあと、代わりに選ぶタブ（折りたたまれたグループを勝手に展開しないよう、見えているタブを優先）</summary>
    private BrowserTab PickNextVisibleTab(int preferredIndex)
    {
        static bool Visible(BrowserTab t) => t.Group == null || !t.Group.Collapsed;
        int start = Math.Clamp(preferredIndex, 0, _tabs.Count - 1);
        for (int i = start; i < _tabs.Count; i++) if (Visible(_tabs[i])) return _tabs[i];
        for (int i = start - 1; i >= 0; i--) if (Visible(_tabs[i])) return _tabs[i];
        return _tabs[start];
    }

    /// <summary>クリック位置がタブグループの見出しチップ内か（タブのドラッグ開始を抑えるため）</summary>
    private static bool IsInGroupChip(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is FrameworkElement { Name: "GroupChip" }) return true;
            d = d is Visual || d is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    // ───────── 追加・削除 ─────────

    private void AddToGroup(BrowserTab tab, TabGroup g)
    {
        if (IsStealth || !_tabs.Contains(tab)) return;
        if (tab.IsPinned) { StatusText.Text = "ピン留めしたタブは、グループに入れられません"; return; }
        if (g.Collapsed && tab == _current) g.Collapsed = false;   // 選択中のタブを折りたたまれたグループに入れたら展開する
        tab.Group = g;
        int last = -1;
        for (int i = 0; i < _tabs.Count; i++) if (_tabs[i].Group == g && _tabs[i] != tab) last = i;
        int from = _tabs.IndexOf(tab);
        if (last >= 0 && from >= 0)
        {
            int to = from < last ? last : last + 1;
            if (from != to) _tabs.Move(from, to);   // グループの最後のタブのすぐ右へ
        }
        RefreshGroups();
        SaveSession();
    }

    private void RemoveFromGroup(BrowserTab tab)
    {
        var g = tab.Group;
        if (g == null) return;
        tab.Group = null;
        int last = -1;
        for (int i = 0; i < _tabs.Count; i++) if (_tabs[i].Group == g) last = i;
        int from = _tabs.IndexOf(tab);
        if (last >= 0 && from >= 0 && from < last) _tabs.Move(from, last);   // グループの途中から外れたら、グループの右隣へ出す
        RefreshGroups();
        SaveSession();
    }

    private void NewGroupWith(BrowserTab tab)
    {
        if (IsStealth || tab.IsPinned || !_tabs.Contains(tab)) return;
        var used = CurrentGroups().Select(x => x.Color).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var color = TabGroup.Palette.Select(p => p.Hex).FirstOrDefault(h => !used.Contains(h)) ?? TabGroup.Palette[1].Hex;
        var dlg = new GroupEditWindow("新しいタブグループ", "", color) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (!_tabs.Contains(tab) || tab.IsPinned) return;
        var g = new TabGroup { Name = dlg.GroupName, Color = dlg.GroupColor };
        AddToGroup(tab, g);
    }

    private void EditGroup(TabGroup g)
    {
        var dlg = new GroupEditWindow("タブグループの設定", g.Name, g.Color) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (!_tabs.Any(t => t.Group == g)) return;
        g.Name = dlg.GroupName;
        g.Color = dlg.GroupColor;
        _tabPanel?.InvalidateMeasure();
        SaveSession();
    }

    private void UngroupAll(TabGroup g)
    {
        foreach (var t in _tabs.Where(t => t.Group == g)) t.Group = null;
        RefreshGroups();
        SaveSession();
    }

    // ───────── 折りたたみ・まとめて閉じる ─────────

    /// <summary>グループを閉じる／畳むとき、代わりに選ぶタブ（グループの外で、見えているもの）</summary>
    private BrowserTab? PickOutside(TabGroup g)
    {
        int first = _tabs.ToList().FindIndex(t => t.Group == g);
        int last = _tabs.ToList().FindLastIndex(t => t.Group == g);
        static bool Visible(BrowserTab t) => t.Group == null || !t.Group.Collapsed;
        return _tabs.Skip(last + 1).FirstOrDefault(Visible) ?? _tabs.Take(Math.Max(first, 0)).LastOrDefault(Visible);
    }

    private void ToggleGroup(TabGroup g)
    {
        if (!g.Collapsed && _current?.Group == g)
        {
            var next = PickOutside(g);
            if (next == null) { StatusText.Text = "ほかに表示するタブがないため、折りたためません"; return; }
            Select(next);
        }
        g.Collapsed = !g.Collapsed;
        RefreshGroups();
        SaveSession();
    }

    private void CloseGroup(TabGroup g)
    {
        var members = _tabs.Where(t => t.Group == g).ToList();
        if (members.Count == 0) return;
        SnapshotBeforeBulkClose(members.Count);
        if (_current?.Group == g && PickOutside(g) is { } next) Select(next);   // 閉じる途中で、グループ内のタブを次々に開かないように
        foreach (var t in members) CloseTab(t);
        if (_tabs.Count == 0) return;
        int closed = members.Count(t => !_tabs.Contains(t));
        StatusText.Text = closed == members.Count
            ? $"グループのタブを閉じました（{closed} 個）"
            : closed > 0
                ? $"グループのタブを {closed} 個閉じました（保護されたタブは残しました）"
                : "保護されたタブがあるため閉じられませんでした";
        if (closed > 0) SaveSession();
    }

    private void NewTabInGroup(TabGroup g) => AsyncHandler.Run(async () =>
    {
        if (IsStealth || !_tabs.Any(t => t.Group == g)) return;
        g.Collapsed = false;
        try { await AddTabAsync(NewTabTarget, group: g); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.NewTabInGroup", ex); }
    }, "MainWindow.NewTabInGroup");

    // ───────── 見出し（チップ）の操作 ─────────

    private void GroupChip_PreviewMouseDown(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;   // タブ本体の操作（選択・ドラッグ・中クリックで閉じる）にしない
        if (e.ChangedButton == MouseButton.Left && ((FrameworkElement)s).DataContext is BrowserTab { Group: { } g }) ToggleGroup(g);
    }

    private void GroupChip_PreviewMouseRightButtonUp(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (s is not FrameworkElement { DataContext: BrowserTab { Group: { } g } } fe) return;
        var menu = new ContextMenu { PlacementTarget = fe };
        if (TryFindResource("NcContextMenu") is Style st) menu.Style = st;
        MenuItem Item(string header, Action act)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => act();
            return mi;
        }
        menu.Items.Add(Item("名前と色を変更(_E)...", () => EditGroup(g)));
        menu.Items.Add(Item(g.Collapsed ? "グループを展開(_C)" : "グループを折りたたむ(_C)", () => ToggleGroup(g)));
        menu.Items.Add(Item("グループに新しいタブ(_N)", () => NewTabInGroup(g)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("グループを解除(_U)", () => UngroupAll(g)));
        menu.Items.Add(Item("グループのタブをすべて閉じる(_X)", () => CloseGroup(g)));
        menu.Items.Add(new Separator());
        // グループのタブの一覧をコピー（形式は「編集」→「すべてのタブをコピー」と同じ。追跡パラメータを除くかどうかも、その設定に従う）
        var copyMenu = new MenuItem { Header = "グループのタブをコピー(_B)" };
        var members = _tabs.Where(x => x.Group == g).ToList();
        void CopyItem(string header, TabListFormat f)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => CopyTabList(members, f, "グループ");
            copyMenu.Items.Add(mi);
        }
        CopyItem("Markdown のリスト(_M)", TabListFormat.Markdown);
        CopyItem("タイトルとURL(_T)", TabListFormat.TitleAndUrl);
        CopyItem("URLだけ(_U)", TabListFormat.UrlOnly);
        menu.Items.Add(copyMenu);
        menu.IsOpen = true;
    }

    // ───────── タブの右クリックメニュー「タブグループ」 ─────────

    private void BuildGroupMenu(MenuItem root, BrowserTab tab)
    {
        root.Items.Clear();
        root.IsEnabled = !tab.IsPinned && !IsStealth;
        if (!root.IsEnabled) return;
        var add = new MenuItem { Header = "新しいグループに追加(_N)..." };
        add.Click += (_, _) => NewGroupWith(tab);
        root.Items.Add(add);
        var groups = CurrentGroups().ToList();
        if (groups.Count > 0) root.Items.Add(new Separator());
        foreach (var g in groups)
        {
            var label = new TextBlock();
            label.Inlines.Add(new System.Windows.Documents.Run("● ") { Foreground = g.Brush });
            label.Inlines.Add(new System.Windows.Documents.Run(g.Name.Length > 0 ? g.Name : "(名前なし)"));
            var mi = new MenuItem { Header = label, IsChecked = tab.Group == g };
            var target = g;
            mi.Click += (_, _) => { if (tab.Group != target) AddToGroup(tab, target); };
            root.Items.Add(mi);
        }
        if (tab.Group != null)
        {
            root.Items.Add(new Separator());
            var rm = new MenuItem { Header = "グループから削除(_R)" };
            rm.Click += (_, _) => RemoveFromGroup(tab);
            root.Items.Add(rm);
        }
    }

    // ───────── ドラッグで並べ替えたあと ─────────

    /// <summary>タブをドラッグして置いたとき、置いた先のグループに入る（グループ外に置いたら外れる）</summary>
    private void AdoptTargetGroup(BrowserTab moving, BrowserTab target)
    {
        if (IsStealth) return;
        if (moving.Group != target.Group) moving.Group = target.Group;
        if (moving == _current && moving.Group is { Collapsed: true } cg) cg.Collapsed = false;
        NormalizeGroupOrder();
        RefreshGroups();
    }

    // ───────── セッション ─────────

    private static void SaveGroupInfo(SessionData data, BrowserTab t)
    {
        int gi = -1;
        if (t.Group is { } g)
        {
            gi = data.Groups.FindIndex(x => ReferenceEquals(x.Ref, g));
            if (gi < 0)
            {
                data.Groups.Add(new SessionGroup { Name = g.Name, Color = g.Color, Collapsed = g.Collapsed, Ref = g });
                gi = data.Groups.Count - 1;
            }
        }
        data.TabGroups.Add(gi);
    }

    /// <param name="tabAt">保存した番号ごとの、実際に作られたタブ（開けなかったものは null）</param>
    private void RestoreGroups(SessionData data, IReadOnlyList<BrowserTab?> tabAt)
    {
        if (data.Groups.Count == 0 || data.TabGroups.Count == 0) return;
        var groups = data.Groups.Select(x => new TabGroup { Name = x.Name, Color = x.Color, Collapsed = x.Collapsed }).ToList();
        for (int i = 0; i < tabAt.Count && i < data.TabGroups.Count; i++)
        {
            if (tabAt[i] is not { } t) continue;
            int gi = data.TabGroups[i];
            if (gi >= 0 && gi < groups.Count && !t.IsPinned) t.Group = groups[gi];
        }
    }
}
