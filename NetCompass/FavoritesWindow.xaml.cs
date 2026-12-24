using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>お気に入りの整理：フォルダーの作成・名前変更・移動・削除と、お気に入りの編集・移動・並べ替え</summary>
public partial class FavoritesWindow : Window
{
    // ツリーの各項目の Tag：フォルダーなら場所（string）、お気に入りなら Favorite
    private readonly HashSet<string> _expanded = new();   // 開いているフォルダー（作り直しても保つ）
    private TreeViewItem? _toSelect;
    private bool _building;

    private readonly Action<string> _openNewTab;
    private readonly Action<List<string>> _openAll;
    private string[] _terms = Array.Empty<string>();   // 検索の語（空なら絞り込まない）
    private TreeViewItem? _firstMatch;

    public FavoritesWindow(Action<string> openNewTab, Action<List<string>> openAll)
    {
        _openNewTab = openNewTab;
        _openAll = openAll;
        InitializeComponent(); WindowSizeMemory.Attach(this);
        // ツリー：Delete で削除。名前・アドレス欄：Enter で保存
        Tree.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Delete) { Delete_Click(s, e); e.Handled = true; }
        };
        System.Windows.Input.KeyEventHandler saveOnEnter = (s, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { Save_Click(s, e); e.Handled = true; }
        };
        // 右クリックした項目を選んでから、メニューを出す
        Tree.PreviewMouseRightButtonDown += (_, e) =>
        {
            for (var d = e.OriginalSource as DependencyObject; d != null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
                if (d is TreeViewItem item) { item.IsSelected = true; item.Focus(); break; }
        };
        // Ctrl+F：検索欄へ。検索欄の Esc は、まず検索を消す（空なら画面を閉じる）。↓ でツリーへ
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.F && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
        SearchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Down && Tree.SelectedItem is TreeViewItem item) { item.Focus(); e.Handled = true; }
        };
        TitleBox.KeyDown += saveOnEnter;
        UrlBox.KeyDown += saveOnEnter;
        Rebuild(null, selectFirst: true);
    }

    private object? Sel => (Tree.SelectedItem as TreeViewItem)?.Tag;

    // ───────── ツリー ─────────

    /// <summary>ツリーを作り直す。select（フォルダーの場所 または Favorite）があれば、それを選ぶ</summary>
    private void Rebuild(object? select, bool selectFirst = false)
    {
        // 選ぶ項目が見えるよう、その親フォルダーを開いておく
        string? folderOfSelect = select switch
        {
            string p => FavPath.Parent(p),
            Favorite f => FavPath.Normalize(f.Folder),
            _ => null,
        };
        // 絞り込み中は全部開いて見せるので、開閉の記憶は変えない
        if (_terms.Length == 0)
            for (var p = folderOfSelect; p != null; p = FavPath.Parent(p)) _expanded.Add(p);

        _building = true;
        Tree.Items.Clear();
        _toSelect = null;
        _firstMatch = null;
        Fill(Tree.Items, null, select, false);
        if (_terms.Length > 0) _toSelect ??= _firstMatch;
        else if (_toSelect == null && selectFirst && Tree.Items.Count > 0) _toSelect = Tree.Items[0] as TreeViewItem;
        if (_toSelect != null)
        {
            _toSelect.IsSelected = true;
            _toSelect.BringIntoView();
        }
        _building = false;
        UpdateEditor();
    }

    private bool Matches(params string[] texts)
        => _terms.All(t => texts.Any(x => x.Contains(t, StringComparison.OrdinalIgnoreCase)));

    /// <param name="showAll">上のフォルダーの名前が検索に一致した（中はすべて出す）</param>
    private void Fill(ItemCollection target, string? folder, object? select, bool showAll)
    {
        bool filtering = _terms.Length > 0;
        foreach (var f in App.Favorites.ChildFolders(folder).ToList())
        {
            var path = f;
            var node = new TreeViewItem
            {
                Header = MakeHeader((System.Windows.Media.ImageSource)FindResource("IconFolder"), FavPath.NameOf(path)),
                Tag = path,
                IsExpanded = filtering || _expanded.Contains(path),
            };
            // 子の項目の開閉も同じイベントで届くので、自分自身のものだけ拾う
            if (!filtering)
            {
                node.Expanded += (_, ev) => { if (ReferenceEquals(ev.OriginalSource, node)) _expanded.Add(path); };
                node.Collapsed += (_, ev) => { if (ReferenceEquals(ev.OriginalSource, node)) _expanded.Remove(path); };
            }
            bool nameHit = filtering && Matches(FavPath.NameOf(path));
            if (nameHit) _firstMatch ??= node;
            Fill(node.Items, path, select, showAll || nameHit);
            if (filtering && !showAll && !nameHit && node.Items.Count == 0) continue;
            target.Add(node);
            if (select is string sp && sp == path) _toSelect = node;
        }
        foreach (var fav in App.Favorites.ItemsIn(folder).ToList())
        {
            if (filtering && !showAll && !Matches(fav.Title, fav.Url, UrlHelper.ToDisplay(fav.Url))) continue;
            var node = new TreeViewItem
            {
                Header = MakeHeader(fav.Icon ?? (System.Windows.Media.ImageSource)FindResource("IconGlobe"), fav.Title),
                Tag = fav,
            };
            target.Add(node);
            if (filtering) _firstMatch ??= node;
            if (ReferenceEquals(select, fav)) _toSelect = node;
        }
    }

    private static StackPanel MakeHeader(System.Windows.Media.ImageSource icon, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new Image { Source = icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 5, 0) });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private void Tree_SelectedItemChanged(object s, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!_building) UpdateEditor();
    }

    private void Search_Changed(object s, TextChangedEventArgs e)
    {
        _terms = SearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Rebuild(Sel, selectFirst: true);
    }

    // ───────── 右クリックメニュー ─────────

    private void Tree_ContextMenuOpening(object s, ContextMenuEventArgs e)
    {
        var sel = Sel;
        MenuOpen.Visibility = MenuCopy.Visibility = sel is Favorite ? Visibility.Visible : Visibility.Collapsed;
        MenuOpenAll.Visibility = sel is string ? Visibility.Visible : Visibility.Collapsed;
        MenuOpenAll.IsEnabled = sel is string path && App.Favorites.CountUnder(path) > 0;
        if (sel == null) e.Handled = true;
    }

    private void OpenNewTab_Click(object s, RoutedEventArgs e)
    {
        if (Sel is not Favorite f) return;
        _openNewTab(f.Url);
        Close();
    }

    private void OpenAll_Click(object s, RoutedEventArgs e)
    {
        if (Sel is not string path) return;
        var urls = App.Favorites.ItemsUnder(path).Select(x => x.Url).ToList();
        if (urls.Count == 0) return;
        if (urls.Count > 5 && !RetroMessage.Show(this, $"{urls.Count} 件のページを、それぞれ新しいタブで開きますか？", "お気に入りの整理", true)) return;
        _openAll(urls);
        Close();
    }

    private void CopyUrl_Click(object s, RoutedEventArgs e)
    {
        if (Sel is not Favorite f) return;
        try { Clipboard.SetText(f.Url); }
        catch (Exception ex) { Program.LogIgnored("FavoritesWindow.CopyUrl_Click", ex); }
    }

    // ───────── 右側の編集欄 ─────────

    private void UpdateEditor()
    {
        var sel = Sel;
        TitleBox.IsEnabled = FolderBox.IsEnabled = sel != null;
        UrlBox.IsEnabled = sel is Favorite;
        UpBtn.IsEnabled = DownBtn.IsEnabled = _terms.Length == 0;   // 絞り込み中は、並びの一部しか見えないので並べ替えない
        UrlPanel.Visibility = sel is string ? Visibility.Collapsed : Visibility.Visible;

        if (sel is Favorite f)
        {
            KindText.Text = "お気に入り";
            FolderLabel.Text = "入れるフォルダー";
            TitleBox.Text = f.Title;
            UrlBox.Text = f.Url;
            BindFolders(null, FavPath.Normalize(f.Folder));
        }
        else if (sel is string path)
        {
            KindText.Text = "フォルダー";
            FolderLabel.Text = "親のフォルダー";
            TitleBox.Text = FavPath.NameOf(path);
            UrlBox.Text = "";
            BindFolders(path, FavPath.Parent(path));   // 自分の中には移せないので、自分と中のフォルダーは出さない
        }
        else
        {
            KindText.Text = "";
            TitleBox.Text = "";
            UrlBox.Text = "";
            FolderBox.ItemsSource = null;
        }
    }

    private void BindFolders(string? exclude, string? current)
    {
        var choices = FolderChoice.Build(exclude);
        FolderBox.ItemsSource = choices;
        FolderBox.SelectedItem = choices.FirstOrDefault(c => c.Folder == current) ?? choices[0];
    }

    private string? ChosenFolder => (FolderBox.SelectedItem as FolderChoice)?.Folder;

    private void Save_Click(object s, RoutedEventArgs e)
    {
        if (Sel is Favorite old)
        {
            var url = UrlBox.Text.Trim();
            if (url.Length == 0) { UrlBox.Focus(); return; }
            var title = TitleBox.Text.Trim();
            var updated = App.Favorites.Update(old, old with
            {
                Title = title.Length == 0 ? url : title,
                Url = url,
                Folder = ChosenFolder,
            });
            Rebuild(updated);
        }
        else if (Sel is string path)
        {
            var name = FavPath.CleanName(TitleBox.Text);
            var cur = path;
            if (name.Length > 0 && name != FavPath.NameOf(path))
            {
                if (!App.Favorites.RenameFolder(path, name))
                {
                    RetroMessage.Show(this, "同じ名前のフォルダーがあるため、名前を変更できません。", "お気に入りの整理");
                    return;
                }
                cur = FavPath.Combine(FavPath.Parent(path), name);
            }
            var parent = ChosenFolder;
            if (parent != FavPath.Parent(cur))
            {
                if (!App.Favorites.MoveFolder(cur, parent))
                {
                    RetroMessage.Show(this, "移動先に同じ名前のフォルダーがあるため、移動できません。", "お気に入りの整理");
                    Rebuild(cur);
                    return;
                }
                cur = FavPath.Combine(parent, FavPath.NameOf(cur));
            }
            Rebuild(cur);
        }
    }

    private void Delete_Click(object s, RoutedEventArgs e)
    {
        if (Sel is Favorite f)
        {
            App.Favorites.RemoveAt(App.Favorites.IndexOfRef(f));
            Rebuild(null, selectFirst: true);
        }
        else if (Sel is string path)
        {
            int n = App.Favorites.CountUnder(path);
            var msg = n == 0
                ? "フォルダー「" + FavPath.NameOf(path) + "」を削除しますか？"
                : "フォルダー「" + FavPath.NameOf(path) + "」と、中のお気に入り " + n + " 件を削除しますか？";
            if (!RetroMessage.Show(this, msg, "お気に入りの整理", true)) return;
            App.Favorites.DeleteFolder(path);
            Rebuild(null, selectFirst: true);
        }
    }

    private void Undo_Click(object s, RoutedEventArgs e)
    {
        if (App.Favorites.UndoDelete()) Rebuild(null, selectFirst: true);
    }

    private void Up_Click(object s, RoutedEventArgs e) => MoveOrder(-1);
    private void Down_Click(object s, RoutedEventArgs e) => MoveOrder(1);

    // 同じフォルダーの中で、フォルダーはフォルダーどうし、お気に入りはお気に入りどうしで入れ替える
    private void MoveOrder(int delta)
    {
        var sel = Sel;
        if (sel is Favorite f) { App.Favorites.MoveItemOrder(f, delta); Rebuild(f); }
        else if (sel is string path) { App.Favorites.MoveFolderOrder(path, delta); Rebuild(path); }
    }

    private void NewFolder_Click(object s, RoutedEventArgs e)
    {
        // 選んでいるフォルダー（お気に入りを選んでいるときは、それが入っているフォルダー）の中に作る
        string? parent = Sel switch
        {
            string p => p,
            Favorite f => FavPath.Normalize(f.Folder),
            _ => null,
        };
        var dlg = new FolderNameWindow("新しいフォルダー") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var path = App.Favorites.AddFolder(parent, dlg.FolderName);
        if (path == null)
        {
            RetroMessage.Show(this, "同じ名前のフォルダーがあるため、作れません。", "お気に入りの整理");
            return;
        }
        SearchBox.Clear();   // 作ったフォルダーが絞り込みで隠れないようにする
        Rebuild(path);
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
