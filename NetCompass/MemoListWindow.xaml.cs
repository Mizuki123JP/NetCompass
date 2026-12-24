using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NetCompass;

/// <summary>ページに貼ったメモを、すべてのページ分まとめて一覧・検索・削除する画面（ツール → メモの一覧）</summary>
public partial class MemoListWindow : Window
{
    public class Row
    {
        public string Text { get; set; } = "";
        public string Page { get; set; } = "";
        public string Time { get; set; } = "";
        public Brush Back { get; set; } = Brushes.White;
        public Brush Edge { get; set; } = Brushes.Gray;
        public MemoStore.MemoEntry Entry { get; set; } = null!;
    }

    private readonly Action<string> _open;
    private readonly Action<List<(string Key, string Id)>> _removed;
    private int _sig;

    /// <param name="open">メモのあるページを開く（ページのキー＝URL を受け取る）</param>
    /// <param name="removed">メモを削除したあと、開いているページの表示からも消すために呼ばれる</param>
    public MemoListWindow(Action<string> open, Action<List<(string Key, string Id)>> removed)
    {
        _open = open;
        _removed = removed;
        InitializeComponent(); WindowSizeMemory.Attach(this);
        Refresh();
        MemoList.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Delete) { DeleteSel_Click(s, e); e.Handled = true; }
        };
        // Ctrl+F：検索欄へ
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
        // 別のウィンドウでメモが増減したときも、戻ってきたら一覧に反映する
        Activated += (_, _) => { if (Signature() != _sig) Refresh(); };
    }

    private static Brush MakeBrush(string hex)
    {
        try
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MemoListWindow.MakeBrush", ignoredEx1); return Brushes.Gray; }
    }

    private static int Signature()
    {
        var h = new HashCode();
        foreach (var e in MemoStore.All())
        {
            h.Add(e.Key); h.Add(e.Memo.Id); h.Add(e.Memo.Updated); h.Add(e.Memo.Text.Length); h.Add(e.Memo.Color);
        }
        return h.ToHashCode();
    }

    private static string Preview(string text)
    {
        var t = Regex.Replace(text ?? "", @"\s+", " ").Trim();
        if (t.Length == 0) return "(空のメモ)";
        return t.Length > 80 ? t.Substring(0, 80) + "…" : t;
    }

    private static string FormatTime(long ms)
    {
        try
        {
            if (ms <= 0 || ms > 253_402_300_799_000) return "";
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("yyyy/MM/dd HH:mm");
        }
        catch (Exception ignoredEx2) { Program.LogIgnored("MemoListWindow.FormatTime", ignoredEx2); return ""; }
    }

    private void Refresh()
    {
        if (MemoList == null || SearchBox == null) return;
        _sig = Signature();
        var all = MemoStore.All();
        var terms = SearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        var rows = all
            .Select(e => new Row
            {
                Text = Preview(e.Memo.Text),
                Page = UrlHelper.ToDisplay(e.Key),
                Time = FormatTime(e.Memo.Updated),
                Back = MakeBrush(MemoStore.Colors.FirstOrDefault(c => c.Key == e.Memo.Color).Back ?? "#FFF4B0"),
                Edge = MakeBrush(MemoStore.Colors.FirstOrDefault(c => c.Key == e.Memo.Color).Edge ?? "#E2C95A"),
                Entry = e,
            })
            // すべての語が、メモの本文かページのアドレスのどちらかに含まれるものだけ（AND 検索）
            .Where(r => terms.All(t => (r.Entry.Memo.Text ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)
                                    || r.Page.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => r.Entry.Memo.Updated)
            .ThenBy(r => r.Page, StringComparer.OrdinalIgnoreCase)
            .ToList();

        MemoList.ItemsSource = rows;
        var pages = rows.Select(r => r.Entry.Key).Distinct().Count();
        CountText.Text = terms.Length == 0
            ? $"{rows.Count} 枚（{pages} ページ）"
            : $"{rows.Count} 枚が見つかりました（全部で {all.Count} 枚）";
    }

    private void OpenSelected()
    {
        if (MemoList.SelectedItem is Row r) _open(r.Entry.Key);   // 一覧は開いたままにして、続けて別のメモも開けるようにする
    }

    /// <summary>選んだメモの本文をコピーする（一覧に出る短縮形ではなく全文。複数なら空行で区切る）</summary>
    private void CopyText_Click(object s, RoutedEventArgs e)
    {
        var texts = MemoList.SelectedItems.OfType<Row>().OrderBy(MemoList.Items.IndexOf)
            .Select(r => r.Entry.Memo.Text ?? "").Where(t => t.Length > 0).ToList();
        if (texts.Count == 0) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine + Environment.NewLine, texts));
            CountText.Text = "本文をコピーしました";
        }
        catch (Exception ex) { Program.LogIgnored("MemoListWindow.CopyText_Click", ex); }
    }

    private void Delete(List<Row> rows, string message)
    {
        if (rows.Count == 0) return;
        if (!RetroMessage.Show(this, message, "メモの一覧", true)) return;
        var items = rows.Select(r => (r.Entry.Key, r.Entry.Memo.Id)).ToList();
        int index = MemoList.SelectedIndex;
        MemoStore.Remove(items);
        _removed(items);   // 開いているページに貼られているメモも消す
        Refresh();
        // 続けて消せるように、消した位置の近くを選び直す
        if (MemoList.Items.Count == 0) return;
        MemoList.SelectedIndex = Math.Clamp(index, 0, MemoList.Items.Count - 1);
        MemoList.ScrollIntoView(MemoList.SelectedItem);
        MemoList.UpdateLayout();
        (MemoList.ItemContainerGenerator.ContainerFromItem(MemoList.SelectedItem) as UIElement)?.Focus();
    }

    private void Search_Changed(object s, System.Windows.Controls.TextChangedEventArgs e) => Refresh();
    private void List_DoubleClick(object s, MouseButtonEventArgs e) => OpenSelected();
    private void Open_Click(object s, RoutedEventArgs e) => OpenSelected();

    private void DeleteSel_Click(object s, RoutedEventArgs e)
    {
        var sel = MemoList.SelectedItems.OfType<Row>().ToList();
        Delete(sel, sel.Count == 1 ? "選択したメモを削除しますか？" : $"選択した {sel.Count} 枚のメモを削除しますか？");
    }

    private void DeleteAll_Click(object s, RoutedEventArgs e)
    {
        // 検索で絞り込んでいるときは、見えているものだけが対象
        var rows = MemoList.Items.OfType<Row>().ToList();
        var filtered = SearchBox.Text.Trim().Length > 0;
        Delete(rows, filtered ? $"表示中の {rows.Count} 枚のメモをすべて削除しますか？" : $"すべてのメモ（{rows.Count} 枚）を削除しますか？");
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
