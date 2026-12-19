using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NetCompass;

// 開いているタブを検索（Ctrl+Shift+A／タブバー右端の検索ボタン）
// タイトル・URL・サイト名・グループ名のどれかに、入力した語（空白区切りでAND）が含まれるタブを出す
public partial class MainWindow
{
    /// <summary>検索結果の1行</summary>
    private sealed class TabSearchItem
    {
        public BrowserTab Tab { get; }
        public string Haystack { get; }
        public ImageSource? Icon => Tab.Favicon;
        public string Title { get; }
        public string Sub { get; }
        public string GroupName { get; }
        public object? GroupBrush => Tab.Group?.Brush;
        public object? GroupText => Tab.Group?.TextBrush;
        public Visibility GroupVis => GroupName.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        public TabSearchItem(BrowserTab tab)
        {
            Tab = tab;
            Title = string.IsNullOrWhiteSpace(tab.Title) ? "(無題)" : tab.Title;
            var url = TabUrl(tab) ?? "";
            var host = Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host)
                ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host)
                : "";
            GroupName = tab.Group?.Name ?? "";
            Sub = host.Length > 0 ? host : url;
            Haystack = $"{Title}\n{url}\n{host}\n{GroupName}";
        }
    }

    private void TabSearch_Click(object s, RoutedEventArgs e) => ToggleTabSearch();

    private void ToggleTabSearch()
    {
        if (TabSearchPopup.IsOpen) { TabSearchPopup.IsOpen = false; return; }
        FsReveal();   // 全画面表示中はタブバーを出す
        TabSearchBox.Text = "";
        RefreshTabSearch();
        TabSearchPopup.IsOpen = true;
    }

    private void TabSearchPopup_Opened(object? s, EventArgs e) =>
        Dispatcher.BeginInvoke(() => { TabSearchBox.Focus(); Keyboard.Focus(TabSearchBox); }, DispatcherPriority.Input);

    private void TabSearchBox_TextChanged(object s, TextChangedEventArgs e) => RefreshTabSearch();

    /// <summary>入力に合うタブを並べ直す（空欄なら全タブ。タブバーと同じ順）</summary>
    private void RefreshTabSearch()
    {
        var terms = TabSearchBox.Text.Split(new[] { ' ', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
        var items = _tabs.Select(t => new TabSearchItem(t))
            .Where(i => terms.All(w => i.Haystack.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        TabSearchList.ItemsSource = items;
        // 空欄のときは、いま表示中のタブを選んでおく。入力があるときは先頭
        var cur = TabSearchBox.Text.Length == 0 ? items.FindIndex(i => i.Tab == _current) : 0;
        TabSearchList.SelectedIndex = items.Count == 0 ? -1 : Math.Max(cur, 0);
        if (TabSearchList.SelectedItem != null) TabSearchList.ScrollIntoView(TabSearchList.SelectedItem);
    }

    private void TabSearchBox_PreviewKeyDown(object s, KeyEventArgs e)
    {
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        int n = TabSearchList.Items.Count;
        switch (key)
        {
            case Key.Down:
            case Key.Up:
                if (n > 0)
                {
                    TabSearchList.SelectedIndex = Math.Clamp(TabSearchList.SelectedIndex + (key == Key.Down ? 1 : -1), 0, n - 1);
                    TabSearchList.ScrollIntoView(TabSearchList.SelectedItem);
                }
                e.Handled = true;
                break;
            case Key.Enter when e.Key == Key.Enter:   // IME の変換確定中の Enter は無視
                ActivateTabSearchItem(TabSearchList.SelectedItem as TabSearchItem);
                e.Handled = true;
                break;
            case Key.Escape:
                TabSearchPopup.IsOpen = false;
                _current?.WebView.Focus();
                e.Handled = true;
                break;
            case Key.A when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift):
                TabSearchPopup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void TabSearchList_MouseUp(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d &&
            ItemsControl.ContainerFromElement(TabSearchList, d) is ListBoxItem { Content: TabSearchItem it })
            ActivateTabSearchItem(it);
    }

    private void ActivateTabSearchItem(TabSearchItem? item)
    {
        if (item == null) return;
        TabSearchPopup.IsOpen = false;
        if (_tabs.Contains(item.Tab)) Select(item.Tab);   // 折りたたまれたグループのタブは Select が展開する
    }
}
