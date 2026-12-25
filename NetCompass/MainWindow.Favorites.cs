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
    // ───────── お気に入り メニュー ─────────

    private void AddFavorite_Click(object s, RoutedEventArgs e)
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        App.Favorites.Add(_current!.Title, core.PageUrl(), _current.Favicon);
        StatusText.Text = "お気に入りに追加しました";
    }

    private void ManageFavorites_Click(object s, RoutedEventArgs e)
        => SubWindow.Open(new FavoritesWindow(OpenInNewTab, urls => _ = OpenTargetsAsync(urls)) { Owner = this });

    private void FavMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, FavMenu)) return;
        for (int i = FavMenu.Items.Count - 1; i >= 0; i--)
            if (FavMenu.Items[i] is FrameworkElement fe && (fe.Tag as string) == "dyn")
                FavMenu.Items.RemoveAt(i);

        FillFolderMenu(FavMenu.Items, null, tagDyn: true, addOpenAll: false);
    }

    // ───────── お気に入りのフォルダー（メニュー・リンクバー） ─────────

    /// <summary>folder（null なら最上位）の中身をメニュー項目にして items に足す。サブフォルダーは入れ子のメニューになる</summary>
    private void FillFolderMenu(ItemCollection items, string? folder, bool tagDyn, bool addOpenAll)
    {
        foreach (var sub in App.Favorites.ChildFolders(folder).ToList())
        {
            var mi = new MenuItem
            {
                Header = FavPath.NameOf(sub).Replace("_", "__"),
                Icon = new Image { Source = (System.Windows.Media.ImageSource)FindResource("IconFolder"), Width = 14, Height = 14 },
            };
            if (tagDyn) mi.Tag = "dyn";
            FillFolderMenu(mi.Items, sub, false, true);
            if (mi.Items.Count == 0) mi.Items.Add(new MenuItem { Header = "（空）", IsEnabled = false });
            items.Add(mi);
        }

        foreach (var f in App.Favorites.ItemsIn(folder).ToList())
        {
            var mi = new MenuItem { Header = f.Title.Replace("_", "__") };
            if (tagDyn) mi.Tag = "dyn";
            if (f.Icon != null) mi.Icon = new Image { Source = f.Icon, Width = 14, Height = 14 };
            var url = f.Url;
            mi.Click += (_, _) => NavigateTo(url);
            // 右クリックは移動せず、編集用のメニューを出す（MenuItem は右ボタンでも Click するので、ここで止める）
            var fav = f;
            mi.PreviewMouseRightButtonDown += (_, e) => e.Handled = true;
            mi.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; ShowFavItemMenu(mi, fav); };
            items.Add(mi);
        }

        if (addOpenAll && folder != null)
        {
            var urls = App.Favorites.ItemsUnder(folder).Select(x => x.Url).ToList();
            if (urls.Count > 0)
            {
                items.Add(new Separator());
                var all = new MenuItem { Header = "中をすべて新しいタブで開く(_O)" };
                all.Click += (_, _) => _ = OpenTargetsAsync(urls);
                items.Add(all);
                if (!IsStealth)
                {
                    var asSet = new MenuItem { Header = "中をタブセットとして保存(_S)..." };
                    asSet.Click += (_, _) => SaveFolderAsTabSet(folder);
                    items.Add(asSet);
                }
            }
        }
    }

    /// <summary>フォルダーの中のお気に入りを右クリックしたときのメニュー</summary>
    private void ShowFavItemMenu(MenuItem target, Favorite f)
    {
        var cm = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.MousePoint, Style = (Style)FindResource("NcContextMenu") };
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => { FavMorePopup.IsOpen = false; action(); };
            cm.Items.Add(item);
        }
        Add("開く(_O)", () => NavigateTo(f.Url));
        Add("新しいタブで開く(_T)", () => _ = AddTabAsync(f.Url));
        cm.Items.Add(new Separator());
        Add("編集(_E)...", () =>
        {
            if (App.Favorites.IndexOfRef(f) < 0) return;
            var dlg = new FavoriteEditWindow(f) { Owner = this };
            if (dlg.ShowDialog() == true) App.Favorites.Update(f, dlg.Result);
        });
        Add("削除(_D)", () =>
        {
            int i = App.Favorites.IndexOfRef(f);
            if (i >= 0 && RetroMessage.Show(this, "「" + f.Title + "」をお気に入りから削除しますか？", "お気に入りの削除", confirm: true))
                App.Favorites.RemoveAt(App.Favorites.IndexOfRef(f));
        });
        cm.IsOpen = true;
    }

    /// <summary>メニューの「フォルダーを指定して追加」：名前・フォルダーを選んで、いまのページをお気に入りに入れる</summary>
    private void AddFavoriteTo_Click(object s, RoutedEventArgs e)
    {
        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null) return;
        var src = core.PageUrl();
        var dlg = new FavoriteEditWindow(
            new Favorite(string.IsNullOrWhiteSpace(tab.Title) ? src : tab.Title, src), "お気に入りに追加") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var r = dlg.Result;
        StatusText.Text = App.Favorites.Add(r.Title, r.Url, tab.Favicon, r.Folder)
            ? "お気に入りに追加しました"
            : "すでにそのフォルダーに登録されています";
    }

    // リンクバーのフォルダー：クリックで中身をメニュー表示
    private void FavFolder_Click(object s, RoutedEventArgs e)
    {
        if (s is not FrameworkElement fe || fe.DataContext is not FavoriteFolder folder) return;
        var cm = new ContextMenu
        {
            PlacementTarget = fe,
            Placement = FavMoreList.IsAncestorOf(fe) ? PlacementMode.Right : PlacementMode.Bottom,   // 「»」の一覧の中なら右に出す
            Style = (Style)FindResource("NcContextMenu"),
        };
        FillFolderMenu(cm.Items, folder.FullPath, false, true);
        if (cm.Items.Count == 0) cm.Items.Add(new MenuItem { Header = "（空）", IsEnabled = false });
        cm.IsOpen = true;
    }

    private static FavoriteFolder? FolderFromMenu(object s)
        => ((s as MenuItem)?.Parent as ContextMenu)?.PlacementTarget is FrameworkElement fe
            ? fe.DataContext as FavoriteFolder : null;

    private void FavFolderOpenAll_Click(object s, RoutedEventArgs e)
    {
        if (FolderFromMenu(s) is not FavoriteFolder fo) return;
        var urls = App.Favorites.ItemsUnder(fo.FullPath).Select(x => x.Url).ToList();
        if (urls.Count > 0) _ = OpenTargetsAsync(urls);
        else StatusText.Text = "このフォルダーにはお気に入りがありません";
    }

    private void FavFolderRename_Click(object s, RoutedEventArgs e)
    {
        if (FolderFromMenu(s) is not FavoriteFolder fo) return;
        var dlg = new FolderNameWindow("フォルダー名の変更", fo.Name) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (!App.Favorites.RenameFolder(fo.FullPath, dlg.FolderName))
            RetroMessage.Show(this, "同じ名前のフォルダーがあるため、名前を変更できません。", "お気に入り");
    }

    private void FavUndo_Click(object s, RoutedEventArgs e)
    {
        StatusText.Text = App.Favorites.UndoDelete() ? "削除したお気に入りを元に戻しました" : "元に戻せる削除はありません";
        UpdateStar();
    }

    private void FavFolderDelete_Click(object s, RoutedEventArgs e)
    {
        if (FolderFromMenu(s) is not FavoriteFolder fo) return;
        int n = App.Favorites.CountUnder(fo.FullPath);
        var msg = n == 0
            ? "フォルダー「" + fo.Name + "」を削除しますか？"
            : "フォルダー「" + fo.Name + "」と、中のお気に入り " + n + " 件を削除しますか？";
        if (RetroMessage.Show(this, msg, "お気に入りの削除", confirm: true))
            App.Favorites.DeleteFolder(fo.FullPath);
    }

    // お気に入りをフォルダーのボタンにドロップすると、そのフォルダーに入る
    private Border? _folderMark;

    private void ClearFolderMark()
    {
        if (_folderMark == null) return;
        _folderMark.Background = System.Windows.Media.Brushes.Transparent;
        _folderMark = null;
    }

    // フォルダーの上：お気に入りは中央に落とすと中へ、端なら前後へ。フォルダー同士は前後の入れ替え
    private static bool OnEdge(double pos, double size)
    {
        double edge = Math.Min(size * 0.25, 10);
        return pos < edge || pos > size - edge;
    }

    private void FavFolder_DragOver(object s, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent("NetCompass.Favorite") || s is not Border b)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        bool row = FavMoreList.IsAncestorOf(b);
        var p = e.GetPosition(b);
        bool reorder = e.Data.GetData("NetCompass.Favorite") is FavoriteFolder
            || OnEdge(row ? p.Y : p.X, row ? b.ActualHeight : b.ActualWidth);
        if (reorder)
        {
            ClearFolderMark();
            if (row) MarkRow(b, e); else MarkItem(b, e);
            return;
        }
        ClearDropMarks();
        ClearRowMark();
        if (!ReferenceEquals(_folderMark, b)) ClearFolderMark();
        _folderMark = b;
        b.SetResourceReference(Border.BackgroundProperty, "C_D3E4FA");
    }

    private void FavFolder_DragLeave(object s, DragEventArgs e)
    {
        ClearFolderMark();
        ClearDropMarks();
        ClearRowMark();
    }

    private void FavFolder_Drop(object s, DragEventArgs e)
    {
        e.Handled = true;
        ClearFolderMark();
        ClearDropMarks();
        ClearRowMark();
        if (s is not FrameworkElement fe || fe.DataContext is not FavoriteFolder folder) return;
        var data = e.Data.GetData("NetCompass.Favorite");
        if (data == null) return;
        bool row = FavMoreList.IsAncestorOf(fe);
        var p = e.GetPosition(fe);
        if (data is Favorite moving && !OnEdge(row ? p.Y : p.X, row ? fe.ActualHeight : fe.ActualWidth))
        {
            App.Favorites.MoveToFolder(moving, folder.FullPath);
            StatusText.Text = "「" + moving.Title + "」を「" + folder.Name + "」フォルダーに入れました";
        }
        else App.Favorites.MoveOnBar(data, folder, row ? InsertBelow(fe, e) : InsertAfter(fe, e));
    }

    private void Favorite_Click(object s, RoutedEventArgs e)
    {
        FavMorePopup.IsOpen = false;
        if (((FrameworkElement)s).Tag is string url) NavigateTo(url);
    }

    // ───────── リンクバー：右クリックで編集 / ドラッグで並べ替え ─────────

    private static Favorite? FavFromMenu(object s)
        => ((s as MenuItem)?.Parent as ContextMenu)?.PlacementTarget is FrameworkElement fe
            ? fe.DataContext as Favorite : null;

    private void FavOpen_Click(object s, RoutedEventArgs e)
    {
        if (FavFromMenu(s) is Favorite f) NavigateTo(f.Url);
    }

    private void FavOpenNewTab_Click(object s, RoutedEventArgs e)
    {
        if (FavFromMenu(s) is Favorite f) _ = AddTabAsync(f.Url);
    }

    private void FavEdit_Click(object s, RoutedEventArgs e)
    {
        if (FavFromMenu(s) is not Favorite f) return;
        int i = App.Favorites.IndexOfRef(f);
        if (i < 0) return;
        var dlg = new FavoriteEditWindow(f) { Owner = this };
        if (dlg.ShowDialog() == true) App.Favorites.Update(f, dlg.Result);
    }

    private void FavDelete_Click(object s, RoutedEventArgs e)
    {
        if (FavFromMenu(s) is not Favorite f) return;
        int i = App.Favorites.IndexOfRef(f);
        if (i >= 0 && RetroMessage.Show(this, "「" + f.Title + "」をお気に入りから削除しますか？", "お気に入りの削除", confirm: true))
            App.Favorites.RemoveAt(i);
    }

    private Point _favDragStart;
    private object? _favDragItem;   // Favorite か FavoriteFolder

    private void FavItem_PreviewMouseDown(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        _favDragStart = e.GetPosition(null);
        _favDragItem = (s as FrameworkElement)?.DataContext;
    }

    private void FavItem_PreviewMouseMove(object s, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _favDragItem == null) return;
        var d = e.GetPosition(null) - _favDragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var item = _favDragItem;
        _favDragItem = null;
        DragDrop.DoDragDrop((DependencyObject)s, new DataObject("NetCompass.Favorite", item), DragDropEffects.Move);
        ClearDropMarks();
    }

    private void FavItem_PreviewMouseUp(object s, MouseButtonEventArgs e) => _favDragItem = null;

    // 挿入位置を示す青い線（ボタンの左端 or 右端）
    private Border? _markedItem;

    private void ClearDropMarks()
    {
        if (_markedItem == null) return;
        _markedItem.BorderThickness = new Thickness(0);
        _markedItem.Padding = new Thickness(2, 0, 2, 0);
        _markedItem = null;
    }

    private static bool InsertAfter(FrameworkElement fe, DragEventArgs e)
        => e.GetPosition(fe).X > fe.ActualWidth / 2;

    private void MarkItem(Border b, DragEventArgs e)
    {
        if (!ReferenceEquals(_markedItem, b)) ClearDropMarks();
        _markedItem = b;
        bool after = InsertAfter(b, e);
        b.SetResourceReference(Border.BorderBrushProperty, "C_2A5090");
        b.BorderThickness = after ? new Thickness(0, 0, 2, 0) : new Thickness(2, 0, 0, 0);
        b.Padding = after ? new Thickness(2, 0, 0, 0) : new Thickness(0, 0, 2, 0);
    }

    private void FavItem_DragOver(object s, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent("NetCompass.Favorite") || s is not Border b)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        MarkItem(b, e);
    }

    private void FavItem_DragLeave(object s, DragEventArgs e) => ClearDropMarks();

    private void FavItem_Drop(object s, DragEventArgs e)
    {
        e.Handled = true;
        ClearDropMarks();
        if (s is not FrameworkElement fe || fe.DataContext is not Favorite target) return;
        if (e.Data.GetData("NetCompass.Favorite") is { } moving)
            App.Favorites.MoveOnBar(moving, target, InsertAfter(fe, e));
    }

    // リンクバーの空いている所にドロップしたら、いちばん右へ
    private void LinkBar_DragOver(object s, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("NetCompass.Favorite") ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void LinkBar_Drop(object s, DragEventArgs e)
    {
        if (e.Data.GetData("NetCompass.Favorite") is not { } moving) return;
        App.Favorites.MoveOnBar(moving, null, true);
        e.Handled = true;
    }

    // ───────── リンクバーに収まらないお気に入り（「»」の一覧） ─────────

    private FavBarPanel? _favPanel;

    private void FavBarPanel_Loaded(object s, RoutedEventArgs e)
    {
        if (s is not FavBarPanel p || ReferenceEquals(p, _favPanel)) return;
        _favPanel = p;
        p.HiddenCountChanged += RefreshFavMore;
        RefreshFavMore();
    }

    /// <summary>お気に入りが増減したとき、アドレスバーの星を更新する（ウィンドウを閉じるときに購読を解除する）</summary>
    private void OnFavoritesChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateStar();

    private void FavBarItems_Changed(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => Dispatcher.BeginInvoke(new Action(RefreshFavMore), System.Windows.Threading.DispatcherPriority.Loaded);

    /// <summary>隠れているお気に入りを「»」の一覧に入れ、ボタンを出し入れする</summary>
    private void RefreshFavMore()
    {
        var all = App.Favorites.BarItems;
        int hidden = Math.Min(_favPanel?.HiddenCount ?? 0, all.Count);
        FavMoreList.ItemsSource = all.Skip(all.Count - hidden).ToList();
        FavMoreBtn.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (hidden == 0) FavMorePopup.IsOpen = false;
    }

    private void FavMore_Click(object s, RoutedEventArgs e) => FavMorePopup.IsOpen = !FavMorePopup.IsOpen;

    // お気に入りをドラッグして「»」に重ねると、一覧が開いて、その中へ落とせる
    private void FavMore_DragEnter(object s, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("NetCompass.Favorite")) FavMorePopup.IsOpen = true;
    }

    private void FavMorePopup_Closed(object? s, EventArgs e) => ClearRowMark();

    // 一覧の中での挿入位置を示す青い線（行の上端 or 下端）
    private Border? _markedRow;

    private void ClearRowMark()
    {
        if (_markedRow == null) return;
        _markedRow.BorderThickness = new Thickness(0);
        _markedRow.Padding = new Thickness(0, 1, 0, 1);
        _markedRow = null;
    }

    private static bool InsertBelow(FrameworkElement fe, DragEventArgs e) => e.GetPosition(fe).Y > fe.ActualHeight / 2;

    private void MarkRow(Border b, DragEventArgs e)
    {
        if (!ReferenceEquals(_markedRow, b)) ClearRowMark();
        _markedRow = b;
        b.SetResourceReference(Border.BorderBrushProperty, "C_2A5090");
        b.Padding = new Thickness(0);
        b.BorderThickness = InsertBelow(b, e) ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
    }

    private void FavRow_DragOver(object s, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent("NetCompass.Favorite") || s is not Border b)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        MarkRow(b, e);
    }

    private void FavRow_DragLeave(object s, DragEventArgs e) => ClearRowMark();

    private void FavRow_Drop(object s, DragEventArgs e)
    {
        e.Handled = true;
        ClearRowMark();
        if (s is not FrameworkElement fe || fe.DataContext is not Favorite target) return;
        if (e.Data.GetData("NetCompass.Favorite") is { } moving)
            App.Favorites.MoveOnBar(moving, target, InsertBelow(fe, e));
    }
}
