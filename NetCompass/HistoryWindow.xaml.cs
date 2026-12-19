using System.Windows;
using System.Windows.Input;

namespace NetCompass;

public partial class HistoryWindow : Window
{
    public class Row
    {
        public string Title { get; set; } = "";
        public System.Windows.Media.ImageSource? Icon { get; set; }
        public string Display { get; set; } = "";
        public string Snippet { get; set; } = "";   // 本文の一致した付近（本文検索がオンで、本文に一致があったときだけ）
        public DateTime Time { get; set; }
        public HistoryEntry Entry { get; set; } = null!;
    }

    private readonly Action<string> _open;

    public HistoryWindow(Action<string> open)
    {
        _open = open;
        InitializeComponent(); WindowSizeMemory.Attach(this);
        Refresh();
        Loaded += (_, _) => SearchBox.Focus();
        // 検索欄：Enter で選択中（なければ先頭）を開く。↓ で一覧へ
        SearchBox.PreviewKeyDown += (_, e) =>
        {
            if (HistList.Items.Count == 0 || e.Key is not (Key.Enter or Key.Down)) return;
            if (HistList.SelectedIndex < 0) HistList.SelectedIndex = 0;
            if (e.Key == Key.Enter) OpenSelected();
            else
            {
                HistList.ScrollIntoView(HistList.SelectedItem);
                HistList.UpdateLayout();
                (HistList.ItemContainerGenerator.ContainerFromItem(HistList.SelectedItem) as UIElement)?.Focus();
            }
            e.Handled = true;
        };
        // 一覧：Enter で開く、Delete で選択を削除
        HistList.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
            else if (e.Key == Key.Delete) { DeleteSel_Click(s, e); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
    }

    private void Refresh()
    {
        if (HistList == null || SearchBox == null) return;
        var q = SearchBox.Text.Trim();
        bool textSearch = App.Settings.Data.IndexPageText && App.Settings.Data.SaveHistory;
        SearchLabel.Text = textSearch ? "履歴を検索（本文も対象）:" : "履歴を検索:";

        // 本文検索がオンなら、本文に一致したページも探す（空白区切りの語をすべて含むページ）
        var hits = new Dictionary<string, PageSearchHit>(StringComparer.Ordinal);
        if (textSearch && q.Length > 0)
            foreach (var h in PageIndex.Search(q)) hits[h.Entry.Url] = h;

        var rows = new List<Row>();
        var shown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in App.History.Items)
        {
            PageSearchHit? hit = null;
            if (hits.Count > 0) hits.TryGetValue(PageIndex.KeyOf(h.Url), out hit);
            if (q.Length > 0 && hit == null
                && !h.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !UrlHelper.ToDisplay(h.Url).Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            rows.Add(new Row { Title = h.Title, Icon = SiteIcons.Get(h.Url), Display = UrlHelper.ToDisplay(h.Url), Snippet = hit?.Snippet ?? "", Time = h.Time, Entry = h });
            if (hit != null) shown.Add(hit.Entry.Url);
        }
        // 履歴の一覧にはもう無い（3,000件を超えて消えた）が、本文の索引にはあるページ
        foreach (var hit in hits.Values.OrderByDescending(x => x.Score))
        {
            if (shown.Contains(hit.Entry.Url)) continue;
            var e = hit.Entry;
            rows.Add(new Row
            {
                Title = string.IsNullOrWhiteSpace(e.Title) ? UrlHelper.ToDisplay(e.Url) : e.Title,
                Icon = SiteIcons.Get(e.Url), Display = UrlHelper.ToDisplay(e.Url), Snippet = hit.Snippet, Time = e.Time,
                Entry = new HistoryEntry(string.IsNullOrWhiteSpace(e.Title) ? UrlHelper.ToDisplay(e.Url) : e.Title, e.Url, e.Time),
            });
        }
        HistList.ItemsSource = rows;
        CountText.Text = textSearch || !App.Settings.Data.SaveHistory ? $"{rows.Count} 件"
            : $"{rows.Count} 件（本文検索は、環境設定でオンにできます）";
    }

    private void OpenSelected()
    {
        if (HistList.SelectedItem is Row r)
        {
            _open(r.Entry.Url);
            Close();   // 開いたら履歴ウィンドウは閉じる
        }
    }

    private void Search_Changed(object s, System.Windows.Controls.TextChangedEventArgs e) => Refresh();
    private void List_DoubleClick(object s, MouseButtonEventArgs e) => OpenSelected();
    private void Open_Click(object s, RoutedEventArgs e) => OpenSelected();

    private void DeleteSel_Click(object s, RoutedEventArgs e)
    {
        var selected = HistList.SelectedItems.OfType<Row>().ToList();
        if (selected.Count == 0) return;
        int index = HistList.SelectedIndex;
        foreach (var r in selected) App.History.Remove(r.Entry);
        Refresh();
        // 続けて消せるように、消した位置の近くを選び直す
        if (HistList.Items.Count == 0) return;
        HistList.SelectedIndex = Math.Clamp(index, 0, HistList.Items.Count - 1);
        HistList.ScrollIntoView(HistList.SelectedItem);
        HistList.UpdateLayout();
        (HistList.ItemContainerGenerator.ContainerFromItem(HistList.SelectedItem) as UIElement)?.Focus();
    }

    private void DeleteAll_Click(object s, RoutedEventArgs e)
    {
        if (RetroMessage.Show(this, "履歴をすべて削除しますか？", "履歴", true))
        {
            App.History.Clear();
            MainWindow.ClearSavedBackHistoryAll();   // 休止前に控えた履歴も一緒に消す
            Refresh();
        }
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
