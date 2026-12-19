using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NetCompass;

// 環境設定の「左にカテゴリ一覧、右に選択したカテゴリの設定内容」の仕組み。
//   ・右側の SettingsRoot の直下には、カテゴリごとの区画（StackPanel）が並ぶ。区画の Tag が、左の一覧に出す名前
//   ・選んだカテゴリの区画だけを表示し、ほかは隠す（項目そのものは、隠れていても残っているので、OK で全カテゴリの値が保存される）
//   ・設定の検索と、クイックコマンドからのジャンプは、項目があるカテゴリを自動で選んでから、その位置まで進める
public partial class SettingsWindow
{
    private List<StackPanel> _pages = new();

    private void InitCategories()
    {
        _pages = SettingsRoot.Children.OfType<StackPanel>().ToList();
        // 検索中に名前の後ろの件数を書き換えても選択が外れないよう、ListBoxItem にして中身だけを差し替える
        foreach (var pg in _pages) CategoryList.Items.Add(new ListBoxItem { Content = pg.Tag as string ?? "" });
        if (_pages.Count == 0) return;
        CategoryList.SelectedIndex = Math.Clamp(App.Settings.Data.SettingsCategory, 0, _pages.Count - 1);
    }

    private void CategoryList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        int idx = CategoryList.SelectedIndex;
        if (idx < 0 || idx >= _pages.Count) return;
        for (int i = 0; i < _pages.Count; i++)
            _pages[i].Visibility = i == idx ? Visibility.Visible : Visibility.Collapsed;
        ResetCategoryButton.IsEnabled = LoaderOf(_pages[idx]) != null;
        ClearHitAdorner();   // 検索の枠は、前のカテゴリの項目に付いていたもの
        SettingsScroll.ScrollToTop();

        // 検索中に、一致した項目があるカテゴリへ手で戻ったときは、枠を付け直す
        if (!_showingHit && _searchIndex >= 0 && _searchIndex < _searchHits.Count)
        {
            var target = _searchHits[_searchIndex].Target;
            if (PageIndexOf(target) == idx)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (CategoryList.SelectedIndex == idx) AttachHitAdorner(target);
                }));
        }
    }

    /// <summary>
    /// 左の一覧の名前を作り直す。検索中は「全般 (3)」のように、そのカテゴリで一致した項目の数を付ける（0件は (0)）。
    /// 検索していないときは、名前だけに戻す
    /// </summary>
    private void UpdateCategoryCounts(bool searching)
    {
        var counts = new int[_pages.Count];
        foreach (var hit in _searchHits)
        {
            int i = PageIndexOf(hit.Target);
            if (i >= 0) counts[i]++;
        }
        for (int i = 0; i < _pages.Count; i++)
        {
            var name = _pages[i].Tag as string ?? "";
            ((ListBoxItem)CategoryList.Items[i]).Content = searching ? $"{name} ({counts[i]})" : name;
        }
    }

    /// <summary>項目があるカテゴリの番号（見つからないときは -1）</summary>
    private int PageIndexOf(DependencyObject? d)
    {
        while (d != null)
        {
            var parent = LogicalTreeHelper.GetParent(d);
            if (parent == SettingsRoot) return d is StackPanel sp ? _pages.IndexOf(sp) : -1;
            d = parent;
        }
        return -1;
    }

    /// <summary>項目があるカテゴリを、右側に出す</summary>
    private void ShowPageOf(FrameworkElement target)
    {
        int i = PageIndexOf(target);
        if (i >= 0 && CategoryList.SelectedIndex != i) CategoryList.SelectedIndex = i;
    }

    /// <summary>
    /// 項目が、設定として表示されうるものか。カテゴリの区画そのものが隠れているだけなら「表示されうる」とみなす
    /// （項目やその入れ物が、ほかの理由で隠れているときは、これまでどおり対象にしない）
    /// </summary>
    private bool IsShownIgnoringPage(FrameworkElement target)
    {
        DependencyObject? d = target;
        while (d != null && d != SettingsRoot)
        {
            var parent = LogicalTreeHelper.GetParent(d);
            if (parent == SettingsRoot) break;   // カテゴリの区画。ここは見ない
            if (d is UIElement u && u.Visibility != Visibility.Visible) return false;
            d = parent;
        }
        return true;
    }
}
