using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetCompass;

/// <summary>「あとで読む」リストの画面。未読・既読で絞り込み、そのまま開く／リーダーモードで開く／既読の切り替え／削除ができる</summary>
public partial class ReadingListWindow : Window
{
    public class Row
    {
        public string Title { get; set; } = "";
        public System.Windows.Media.ImageSource? Icon { get; set; }
        public string Display { get; set; } = "";
        public DateTime Added { get; set; }
        public bool IsUnread { get; set; }
        public string StateText => IsUnread ? "未読" : "既読";
        public ReadingItem Entry { get; set; } = null!;
    }

    private static ReadingListWindow? _instance;

    /// <summary>
    /// すでに開いていれば前面に出し、なければ開く。
    /// open の引数は (開くURLの一覧, リーダーモードで開くか)。別のウィンドウから呼ばれたときは、そのウィンドウ用に開き直す
    /// </summary>
    public static void ShowWindow(Window owner, Action<IReadOnlyList<string>, bool> open, Action<string> openBackground, bool archive = false)
    {
        if (_instance != null && !ReferenceEquals(SubWindow.OwnerOf(_instance), owner))
            _instance.Close();   // Closed で _instance が空になる

        if (_instance == null)
        {
            _instance = new ReadingListWindow(open, openBackground) { Owner = owner };
            _instance.Closed += (_, _) => _instance = null;
            if (archive) _instance.FilterBox.SelectedIndex = 2;   // 既読
            _instance.Show();
        }
        else
        {
            if (archive) _instance.FilterBox.SelectedIndex = 2;   // 既読
            if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
            _instance.Activate();
        }
    }

    private readonly Action<IReadOnlyList<string>, bool> _open;

    private readonly Action<string> _openBackground;

    // 「元に戻す」用。1回の削除でまとめて1つ。この画面を閉じると忘れる
    private readonly Stack<List<ReadingItem>> _undo = new();

    private ReadingListWindow(Action<IReadOnlyList<string>, bool> open, Action<string> openBackground)
    {
        _open = open;
        _openBackground = openBackground;
        InitializeComponent(); WindowSizeMemory.Attach(this);
        App.ReadingList.Items.CollectionChanged += OnItemsChanged;
        Closed += (_, _) => App.ReadingList.Items.CollectionChanged -= OnItemsChanged;
        Refresh(null);
        // 中クリック：裏のタブで開いて既読にする（この画面は閉じないので、続けて開ける）
        ReadList.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || e.OriginalSource is not DependencyObject d
                || ItemsControl.ContainerFromElement(ReadList, d) is not ListViewItem { DataContext: Row r }) return;
            e.Handled = true;
            _openBackground(r.Entry.Url);
            var scroll = FindScrollViewer(ReadList);
            double offset = scroll?.VerticalOffset ?? 0;
            App.ReadingList.SetRead(r.Entry.Url, true);
            // 既読にすると一覧が作り直されるので、スクロール位置を戻す
            ReadList.UpdateLayout();
            scroll?.ScrollToVerticalOffset(offset);
            CountText.Text = "裏のタブで開きました";
        };
        // Ctrl+F：検索欄へ
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
            // Ctrl+Z：削除を元に戻す（検索欄の入力を戻せるときは、そちらを優先）
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control
                     && Keyboard.FocusedElement is not TextBox { CanUndo: true }) { Undo(); e.Handled = true; }
        };
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } found) return found;
        }
        return null;
    }

    // 別の場所（アドレスバーのボタンなど）でリストが変わったときも、開いている画面に反映する
    private void OnItemsChanged(object? s, NotifyCollectionChangedEventArgs e)
        => Refresh(SelectedRows().Select(r => r.Entry.Url).ToHashSet(StringComparer.Ordinal));

    private List<Row> SelectedRows() => ReadList?.SelectedItems.OfType<Row>().ToList() ?? new List<Row>();

    private void Refresh(HashSet<string>? keepSelected)
    {
        if (ReadList == null || SearchBox == null || FilterBox == null) return;   // 画面を作っている途中
        var q = SearchBox.Text.Trim();
        int filter = FilterBox.SelectedIndex;   // 0:すべて 1:未読 2:既読

        var terms = q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var rows = App.ReadingList.Items
            .Where(x => filter == 0 || (filter == 1 && !x.Read) || (filter == 2 && x.Read))
            // 空白区切りの語を、すべて含むもの（AND 検索）
            .Where(x => terms.All(t => x.Title.Contains(t, StringComparison.OrdinalIgnoreCase)
                                    || UrlHelper.ToDisplay(x.Url).Contains(t, StringComparison.OrdinalIgnoreCase)))
            .Select(x => new Row
            {
                Title = x.Title,
                Icon = SiteIcons.Get(x.Url),
                Display = UrlHelper.ToDisplay(x.Url),
                Added = x.Added,
                IsUnread = !x.Read,
                Entry = x,
            })
            .ToList();

        ReadList.ItemsSource = rows;
        if (keepSelected != null)
            foreach (var r in rows.Where(r => keepSelected.Contains(r.Entry.Url))) ReadList.SelectedItems.Add(r);

        int total = App.ReadingList.Items.Count, unread = App.ReadingList.UnreadCount;
        CountText.Text = total == 0
            ? "あとで読むリストは空です（アドレスバーの「あとで読む」ボタンで追加できます）"
            : $"未読 {unread} 件 / 全 {total} 件" + (rows.Count != total ? $"（{rows.Count} 件を表示）" : "");
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (OpenBtn == null) return;
        var sel = SelectedRows();
        bool any = sel.Count > 0;
        OpenBtn.IsEnabled = any;
        OpenReaderBtn.IsEnabled = any;
        DeleteBtn.IsEnabled = any;
        ReadBtn.IsEnabled = sel.Any(r => r.IsUnread);
        UnreadBtn.IsEnabled = sel.Any(r => !r.IsUnread);
        DeleteReadBtn.IsEnabled = App.ReadingList.Items.Any(x => x.Read);
    }

    private void Menu_Opened(object s, RoutedEventArgs e)
    {
        var sel = SelectedRows();
        MenuRead.IsEnabled = sel.Any(r => r.IsUnread);
        MenuUnread.IsEnabled = sel.Any(r => !r.IsUnread);
        MenuUndo.IsEnabled = _undo.Count > 0;
    }

    // ───────── 開く ─────────

    private void OpenSelected(bool reader)
    {
        var sel = SelectedRows();
        if (sel.Count == 0) return;
        if (sel.Count > 5 && !RetroMessage.Show(this, $"{sel.Count} 件のページを、それぞれ新しいタブで開きますか？", "あとで読む", true)) return;

        var urls = sel.Select(r => r.Entry.Url).ToList();
        _open(urls, reader);
        // 開いたものは、既読にする（一覧の並びは変わらない）
        foreach (var u in urls) App.ReadingList.SetRead(u, true);
        Close();   // 履歴と同じく、開いたらこの画面は閉じる
    }

    private void Open_Click(object s, RoutedEventArgs e) => OpenSelected(false);
    private void OpenReader_Click(object s, RoutedEventArgs e) => OpenSelected(true);
    private void List_DoubleClick(object s, MouseButtonEventArgs e)
    {
        // 見出しや空白のダブルクリックでは開かない
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(ReadList, d) is ListViewItem)
            OpenSelected(false);
    }

    private void List_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { OpenSelected(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; }   // Shift+Enter はリーダーモード
        else if (e.Key == Key.Delete) { DeleteSel_Click(s, e); e.Handled = true; }
    }

    private void List_SelectionChanged(object s, SelectionChangedEventArgs e) => UpdateButtons();

    // ───────── 既読・未読 / 削除 ─────────

    private void MarkRead_Click(object s, RoutedEventArgs e)
    {
        foreach (var r in SelectedRows().Where(r => r.IsUnread)) App.ReadingList.SetRead(r.Entry.Url, true);
    }

    private void MarkUnread_Click(object s, RoutedEventArgs e)
    {
        foreach (var r in SelectedRows().Where(r => !r.IsUnread)) App.ReadingList.SetRead(r.Entry.Url, false);
    }

    private void DeleteSel_Click(object s, RoutedEventArgs e)
    {
        var items = SelectedRows().Select(r => r.Entry).ToList();
        if (items.Count == 0) return;
        foreach (var it in items) App.ReadingList.Remove(it);
        Removed(items);
    }

    private void DeleteRead_Click(object s, RoutedEventArgs e)
    {
        int n = App.ReadingList.Items.Count(x => x.Read);
        if (n == 0) return;
        if (RetroMessage.Show(this, $"既読の {n} 件をリストから削除しますか？", "あとで読む", true))
        {
            var items = App.ReadingList.Items.Where(x => x.Read).ToList();
            App.ReadingList.RemoveRead();
            Removed(items);
        }
    }

    private void Removed(List<ReadingItem> items)
    {
        _undo.Push(items);
        UndoBtn.IsEnabled = true;
        ReadList.Focus();
        CountText.Text = $"{items.Count} 件を削除しました（Ctrl+Z で元に戻せます）";
    }

    private void Undo_Click(object s, RoutedEventArgs e) => Undo();

    private void Undo()
    {
        if (_undo.Count == 0) return;
        int n = _undo.Pop().Count(App.ReadingList.Restore);
        UndoBtn.IsEnabled = _undo.Count > 0;
        CountText.Text = n > 0 ? $"{n} 件を元に戻しました" : "同じページが登録し直されているため、戻すものはありません";
    }

    private void CopyUrl_Click(object s, RoutedEventArgs e)
    {
        var urls = SelectedRows().Select(r => r.Entry.Url).ToList();
        if (urls.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, urls)); } catch (Exception ignoredEx1) { Program.LogIgnored("ReadingListWindow.CopyUrl_Click", ignoredEx1); }
    }

    // ───────── 絞り込み・検索 ─────────

    private void Filter_Changed(object s, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, FilterBox)) return;   // 中のリストなどの通知は無視
        Refresh(null);
    }

    private void Search_Changed(object s, TextChangedEventArgs e) => Refresh(null);
    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
