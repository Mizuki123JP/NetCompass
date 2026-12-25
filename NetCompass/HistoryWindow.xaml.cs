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
        /// <summary>日時の表示（今日・昨日は、言葉にする）</summary>
        public string TimeText => Time.Date == DateTime.Today ? "今日 " + Time.ToString("HH:mm")
            : Time.Date == DateTime.Today.AddDays(-1) ? "昨日 " + Time.ToString("HH:mm")
            : Time.ToString("yyyy/MM/dd HH:mm");
        public HistoryEntry Entry { get; set; } = null!;
    }

    private readonly Action<string> _open, _openNewTab, _openBackground;

    // 「元に戻す」用。1回の削除でまとめて1つ。この画面を閉じると忘れる
    private readonly Stack<(int ClearCount, List<(HistoryEntry? Entry, (PageIndexEntry, int)? Page)> Removed)> _undo = new();

    public HistoryWindow(Action<string> open, Action<string> openNewTab, Action<string> openBackground)
    {
        _open = open;
        _openNewTab = openNewTab;
        _openBackground = openBackground;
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
        // 中クリック：裏のタブで開く（この画面は閉じないので、続けて開ける）
        HistList.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || e.OriginalSource is not DependencyObject d
                || System.Windows.Controls.ItemsControl.ContainerFromElement(HistList, d)
                    is not System.Windows.Controls.ListViewItem { DataContext: Row r }) return;
            _openBackground(r.Entry.Url);
            CountText.Text = "裏のタブで開きました";
            e.Handled = true;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
            // Ctrl+Z：削除を元に戻す（検索欄の入力を戻せるときは、そちらを優先）
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control
                     && Keyboard.FocusedElement is not System.Windows.Controls.TextBox { CanUndo: true }) { Undo(); e.Handled = true; }
        };
    }

    private void Refresh()
    {
        if (HistList == null || SearchBox == null) return;
        var q = SearchBox.Text.Trim();
        bool textSearch = App.Settings.Data.IndexPageText && App.Settings.Data.SaveHistory;
        SearchLabel.Text = textSearch ? "履歴を検索（本文も対象）:" : "履歴を検索:";

        // 「site:ホスト名」は、そのホストのページだけ（完全一致）。右クリックの「このサイトで絞り込む」で入る
        var words = q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var sites = words.Where(w => w.StartsWith(SitePrefix, StringComparison.OrdinalIgnoreCase) && w.Length > SitePrefix.Length)
            .Select(w => w[SitePrefix.Length..]).ToList();
        q = string.Join(" ", words.Where(w => !w.StartsWith(SitePrefix, StringComparison.OrdinalIgnoreCase)));
        bool SiteMatch(string url) => sites.All(x => HostOf(url).Equals(x, StringComparison.OrdinalIgnoreCase));

        // 本文検索がオンなら、本文に一致したページも探す（空白区切りの語をすべて含むページ）
        var hits = new Dictionary<string, PageSearchHit>(StringComparer.Ordinal);
        if (textSearch && q.Length > 0)
            foreach (var h in PageIndex.Search(q)) hits[h.Entry.Url] = h;

        var terms = q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var rows = new List<Row>();
        var shown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in App.History.Items)
        {
            if (!SiteMatch(h.Url)) continue;
            PageSearchHit? hit = null;
            if (hits.Count > 0) hits.TryGetValue(PageIndex.KeyOf(h.Url), out hit);
            // 空白区切りの語が、すべてタイトルかURLのどちらかに含まれるもの（AND 検索）
            if (hit == null && !terms.All(t => h.Title.Contains(t, StringComparison.OrdinalIgnoreCase)
                                             || UrlHelper.ToDisplay(h.Url).Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
            rows.Add(new Row { Title = h.Title, Icon = SiteIcons.Get(h.Url), Display = UrlHelper.ToDisplay(h.Url), Snippet = hit?.Snippet ?? "", Time = h.Time, Entry = h });
            if (hit != null) shown.Add(hit.Entry.Url);
        }
        // 履歴の一覧にはもう無い（3,000件を超えて消えた）が、本文の索引にはあるページ
        foreach (var hit in hits.Values.OrderByDescending(x => x.Score))
        {
            if (shown.Contains(hit.Entry.Url) || !SiteMatch(hit.Entry.Url)) continue;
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

    private const string SitePrefix = "site:";

    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "";

    /// <summary>右クリックした（先頭の選択）行のサイトだけに絞り込む。検索欄の文字を消すと元に戻る</summary>
    private void FilterSite_Click(object s, RoutedEventArgs e)
    {
        var row = HistList.SelectedItem as Row;
        var host = row == null ? "" : HostOf(row.Entry.Url);
        if (host.Length == 0) { CountText.Text = "この項目は、サイトで絞り込めません"; return; }
        SearchBox.Text = SitePrefix + host;
        SearchBox.CaretIndex = SearchBox.Text.Length;
        SearchBox.Focus();
    }

    private void OpenSelected()
    {
        if (HistList.SelectedItem is Row r)
        {
            _open(r.Entry.Url);
            Close();   // 開いたら履歴ウィンドウは閉じる
        }
    }

    private List<Row> SelectedRows() => HistList.SelectedItems.OfType<Row>().OrderBy(HistList.Items.IndexOf).ToList();

    private void Menu_Opened(object s, RoutedEventArgs e)
    {
        if (s is not System.Windows.Controls.ContextMenu cm) return;
        bool any = HistList.SelectedItems.Count > 0;
        foreach (var mi in cm.Items.OfType<System.Windows.Controls.MenuItem>()) mi.IsEnabled = Equals(mi.Tag, "undo") ? _undo.Count > 0 : any;
    }

    private void OpenNewTab_Click(object s, RoutedEventArgs e)
    {
        var sel = SelectedRows();
        if (sel.Count == 0) return;
        if (sel.Count > 5 && !RetroMessage.Show(this, $"{sel.Count} 件のページを、それぞれ新しいタブで開きますか？", "履歴", true)) return;
        foreach (var r in sel) _openNewTab(r.Entry.Url);
        Close();
    }

    private void CopyUrl_Click(object s, RoutedEventArgs e)
    {
        var urls = SelectedRows().Select(r => r.Entry.Url).ToList();
        if (urls.Count == 0) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, urls));
            CountText.Text = "URLをコピーしました";
        }
        catch (Exception ex) { Program.LogIgnored("HistoryWindow.CopyUrl_Click", ex); }
    }

    private void ReadLater_Click(object s, RoutedEventArgs e)
    {
        var sel = SelectedRows();
        if (sel.Count == 0) return;
        // リストは新しく登録したものが先頭なので、下の行から足して、画面と同じ並びにする
        var results = Enumerable.Reverse(sel).Select(r => App.ReadingList.Add(r.Title, r.Entry.Url)).ToList();
        if (results.Count == 1) { CountText.Text = MainWindow.ReadLaterMessage(results[0]); return; }
        int added = results.Count(x => x is ReadingAddResult.Added or ReadingAddResult.Requeued);
        int invalid = results.Count(x => x == ReadingAddResult.Invalid);
        CountText.Text = $"{added} 件を、あとで読むリストに追加しました"
            + (results.Count - added - invalid is > 0 and var exists ? $"（登録済み {exists} 件）" : "")
            + (invalid > 0 ? $"（追加できないページ {invalid} 件）" : "");
    }

    private void Search_Changed(object s, System.Windows.Controls.TextChangedEventArgs e) => Refresh();
    private void List_DoubleClick(object s, MouseButtonEventArgs e) => OpenSelected();
    private void Open_Click(object s, RoutedEventArgs e) => OpenSelected();

    private void DeleteSel_Click(object s, RoutedEventArgs e)
    {
        var selected = HistList.SelectedItems.OfType<Row>().ToList();
        if (selected.Count == 0) return;
        int index = HistList.SelectedIndex;
        var removed = new List<(HistoryEntry? Entry, (PageIndexEntry, int)? Page)>();
        foreach (var r in selected)
        {
            var page = PageIndex.Peek(r.Entry.Url);
            removed.Add((App.History.Remove(r.Entry) ? r.Entry : null, page));
        }
        _undo.Push((App.History.ClearCount, removed));
        UndoBtn.IsEnabled = true;
        Refresh();
        CountText.Text = $"{selected.Count} 件を削除しました（Ctrl+Z で元に戻せます）";
        // 続けて消せるように、消した位置の近くを選び直す
        if (HistList.Items.Count == 0) { HistList.Focus(); return; }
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
            _undo.Clear();
            UndoBtn.IsEnabled = false;
            MainWindow.ClearSavedBackHistoryAll();   // 休止前に控えた履歴も一緒に消す
            Refresh();
        }
    }

    private void Undo_Click(object s, RoutedEventArgs e) => Undo();

    private void Undo()
    {
        if (_undo.Count == 0) return;
        var (clearCount, removed) = _undo.Pop();
        // 削除のあとで履歴が全削除されていたら、戻さない
        if (clearCount != App.History.ClearCount)
        {
            _undo.Clear();
            CountText.Text = "履歴がすべて削除されたため、元に戻せません";
        }
        else
        {
            foreach (var (entry, page) in removed)
            {
                if (entry != null) App.History.Restore(entry);
                if (page is { } saved && App.Settings.Data.IndexPageText && App.Settings.Data.SaveHistory) PageIndex.Restore(saved);
            }
            Refresh();
            CountText.Text = "削除した履歴を元に戻しました";
        }
        UndoBtn.IsEnabled = _undo.Count > 0;
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
