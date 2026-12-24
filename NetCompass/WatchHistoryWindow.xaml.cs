using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>選んだウォッチの変更履歴を、新しい順に一覧する画面（ウォッチの一覧 → 変更履歴）。見るだけで、閉じても履歴は消えない</summary>
public partial class WatchHistoryWindow : Window
{
    public class Row
    {
        public string Time { get; set; } = "";
        public string Value { get; set; } = "";
        public string Full { get; set; } = "";
        public string FullTime { get; set; } = "";
    }

    private readonly string _id;
    private int? _sig;
    private bool _refreshing;
    private bool _closed;

    /// <param name="watchId">履歴を見るウォッチの Id</param>
    public WatchHistoryWindow(string watchId)
    {
        _id = watchId;
        InitializeComponent(); WindowSizeMemory.Attach(this);
        Refresh();
        // 開いている間に値が変わったときも、一覧に反映する
        WatchHistoryStore.Changed += OnChanged;
        WatchStore.Changed += OnChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            WatchHistoryStore.Changed -= OnChanged;
            WatchStore.Changed -= OnChanged;
        };
    }

    private void OnChanged() => Dispatcher.BeginInvoke(new Action(Refresh));

    private static string FullTime(long ms)
    {
        try
        {
            if (ms <= 0 || ms > 253_402_300_799_000) return "";
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("yyyy/MM/dd HH:mm:ss");
        }
        catch (Exception ex) { Program.LogIgnored("WatchHistoryWindow.FullTime", ex); return ""; }
    }

    private void Refresh()
    {
        if (_closed) return;
        var w = WatchStore.Get(_id);
        if (w == null)
        {
            if (IsLoaded) Close();   // 開いている間にウォッチが削除された
            return;
        }
        var items = WatchHistoryStore.Get(_id);   // 古い順

        // 表示に関わる内容が変わっていなければ、作り直さない（選択やスクロールを保つため）
        var h = new HashCode();
        h.Add(w.Label); h.Add(w.Url); h.Add(items.Count);
        if (items.Count > 0) { h.Add(items[^1].Time); h.Add(items[^1].Text); }
        var sig = h.ToHashCode();
        if (_sig == sig) return;
        _sig = sig;

        NameText.Text = w.Label;
        PageText.Text = UrlHelper.ToDisplay(w.Url) + (WatchStore.IsPageSelector(w.Selector) ? "（ページ全体）" : "");
        PageText.ToolTip = w.Url;
        CountText.Text = $"{items.Count} 件"
            + (items.Count >= WatchHistoryStore.MaxEntries ? $"（保存は {WatchHistoryStore.MaxEntries} 件までで、古いものから消えます）" : "");

        var rows = new List<Row>(items.Count);
        for (int i = items.Count - 1; i >= 0; i--)   // 新しいものが上
        {
            var e = items[i];
            rows.Add(new Row
            {
                Time = WatchWindow.FormatTime(e.Time),
                Value = e.Text.Length == 0 ? "(空)" : WatchWindow.OneLine(e.Text),
                Full = e.Text,
                FullTime = FullTime(e.Time),
            });
        }

        var keep = HistoryList.SelectedItem as Row;
        _refreshing = true;
        try
        {
            HistoryList.ItemsSource = rows;
            if (keep != null)
            {
                var same = rows.FirstOrDefault(r => r.FullTime == keep.FullTime && r.Full == keep.Full);
                if (same != null) HistoryList.SelectedItem = same;
            }
        }
        finally { _refreshing = false; }
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowDetail();
    }

    private void ShowDetail()
    {
        if (HistoryList.SelectedItem is Row r)
        {
            DetailHead.Text = $"{r.FullTime} の値（{r.Full.Length} 文字）";
            DetailBox.Text = r.Full.Length == 0 ? "(空)" : r.Full;
        }
        else
        {
            DetailHead.Text = HistoryList.Items.Count > 0 ? "履歴を選ぶと、その時点の値の全文が表示されます。" : "";
            DetailBox.Text = "";
        }
    }

    private void List_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        ShowDetail();
    }

    // ───────── コピー ─────────

    private void Menu_Opened(object s, RoutedEventArgs e)
    {
        MenuValue.IsEnabled = HistoryList.SelectedItem is Row { Full.Length: > 0 };
        MenuUrl.IsEnabled = WatchStore.Get(_id) != null;
    }

    private void Copy(string? text, string what)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            Clipboard.SetText(text);
            DetailHead.Text = $"{what}をコピーしました。";
        }
        catch (Exception ex) { Program.LogIgnored("WatchHistoryWindow.Copy", ex); DetailHead.Text = "コピーできませんでした。"; }
    }

    private void CopyValue_Click(object s, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not Row r) { DetailHead.Text = "コピーする履歴を、一覧から選んでください。"; return; }
        if (r.Full.Length == 0) { DetailHead.Text = "この値は空なので、コピーできません。"; return; }
        Copy(r.Full, "値");
    }

    private void CopyUrl_Click(object s, RoutedEventArgs e) => Copy(WatchStore.Get(_id)?.Url, "URL");

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
