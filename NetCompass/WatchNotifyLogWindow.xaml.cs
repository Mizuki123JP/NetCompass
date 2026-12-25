using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>ウォッチの通知の履歴（いつ・どのウォッチを・どの通知先へ送って、結果はどうだったか）を、新しい順に一覧する画面。見るだけで、「履歴をすべて消去」以外では消えない</summary>
public partial class WatchNotifyLogWindow : Window
{
    public class Row
    {
        public WatchNotifyEntry Entry { get; init; } = new();
        public string Time { get; init; } = "";
        public string Kind { get; init; } = "";
        public string Label { get; init; } = "";
        public string Destinations { get; init; } = "";
    }

    private int? _sig;
    private bool _refreshing;
    private bool _closed;

    public WatchNotifyLogWindow()
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        Refresh();
        // 開いている間に通知が出たとき・メールや Webhook の結果が分かったときも、一覧に反映する
        WatchNotifyLog.Changed += OnChanged;
        Closed += (_, _) => { _closed = true; WatchNotifyLog.Changed -= OnChanged; };
    }

    private void OnChanged() => Dispatcher.BeginInvoke(new Action(Refresh));

    private static string KindText(WatchNotifyEntry e) => e.Kind switch { WatchNotifyEntry.KindLost => "場所が見つからない", WatchNotifyEntry.KindError => "読み込めない", _ => "値が変わった" };

    private static string Destinations(WatchNotifyEntry e)
    {
        var parts = new List<string>();
        if (e.Toast.Length > 0) parts.Add("画面の通知");
        if (e.Email.Length > 0) parts.Add("メール: " + e.Email);
        if (e.Webhook.Length > 0) parts.Add((e.WebhookKind.Length > 0 ? e.WebhookKind : "Webhook") + ": " + e.Webhook);
        if (e.Screenshot.Length > 0) parts.Add("画像: " + e.Screenshot);
        return parts.Count == 0 ? "（送り先なし）" : string.Join(" ／ ", parts);
    }

    private void Refresh()
    {
        if (_closed) return;
        var all = WatchNotifyLog.All();   // 新しい順

        // 表示に関わる内容が変わっていなければ、作り直さない（選択やスクロールを保つため）
        var h = new HashCode();
        h.Add(all.Count);
        foreach (var e in all) { h.Add(e.Id); h.Add(e.Email); h.Add(e.Webhook); }
        var sig = h.ToHashCode();
        if (_sig == sig) return;
        _sig = sig;

        CountText.Text = $"{all.Count} 件"
            + (all.Count >= WatchNotifyLog.MaxEntries ? $"（保存は {WatchNotifyLog.MaxEntries} 件までで、古いものから消えます）" : "")
            + "　通知先は「通知先の設定」で変えられます。ウォッチの一覧の「変化を通知する」をオフにしている間は、通知も履歴も残りません。";

        var rows = all.Select(e => new Row
        {
            Entry = e,
            Time = WatchWindow.FormatTime(e.Time),
            Kind = KindText(e),
            Label = e.Label,
            Destinations = Destinations(e),
        }).ToList();

        var keepId = (LogList.SelectedItem as Row)?.Entry.Id;
        _refreshing = true;
        try
        {
            LogList.ItemsSource = rows;
            if (keepId != null)
            {
                var same = rows.FirstOrDefault(r => r.Entry.Id == keepId);
                if (same != null) LogList.SelectedItem = same;
            }
        }
        finally { _refreshing = false; }
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowDetail();
    }

    private static string Plain(string s) => s.Replace(WatchDiff.MarkStart.ToString(), "【").Replace(WatchDiff.MarkEnd.ToString(), "】");

    private void ShowDetail()
    {
        if (LogList.SelectedItem is not Row r)
        {
            DetailHead.Text = LogList.Items.Count > 0 ? "通知を選ぶと、その内容と送信の結果が表示されます。" : "";
            DetailBox.Text = "";
            return;
        }
        var e = r.Entry;
        DetailHead.Text = $"{r.Time}　{e.Label}（{r.Kind}）";
        var sb = new StringBuilder();
        sb.AppendLine("ページ: " + UrlHelper.ToDisplay(e.Url));
        sb.AppendLine("通知先: " + Destinations(e));
        sb.AppendLine();
        if (e.Kind == WatchNotifyEntry.KindLost) sb.Append("監視している場所が見つかりませんでした。ページの作りが変わった可能性があります。");
        else if (e.Kind == WatchNotifyEntry.KindError) sb.Append("ページを読み込めない状態が続いています。URL・ネットワーク・サイトの状態を確認してください。");
        else sb.Append("前: ").AppendLine(Plain(e.Before)).Append("今: ").Append(Plain(e.After));
        DetailBox.Text = sb.ToString();
    }

    private void List_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        ShowDetail();
    }

    private void List_DoubleClick(object s, System.Windows.Input.MouseButtonEventArgs e) => Open_Click(s, e);

    private void Open_Click(object s, RoutedEventArgs e)
    {
        if (LogList.SelectedItem is not Row r) { RetroMessage.Show(this, "開く通知を、一覧から選んでください。", "ウォッチの通知履歴"); return; }
        MainWindow.OpenWatchPage(r.Entry.Url);
    }

    // ───────── コピー ─────────

    private void Menu_Opened(object s, RoutedEventArgs e)
    {
        var entry = (LogList.SelectedItem as Row)?.Entry;
        bool changed = entry != null && entry.Kind != WatchNotifyEntry.KindLost && entry.Kind != WatchNotifyEntry.KindError;
        MenuValue.IsEnabled = changed && entry!.After.Length > 0;
        MenuBefore.IsEnabled = changed && entry!.Before.Length > 0;
        MenuUrl.IsEnabled = MenuDetail.IsEnabled = entry != null;
    }

    // 変わった場所の目印は取り除いて、値だけにする
    private static string Raw(string s) => s.Replace(WatchDiff.MarkStart.ToString(), "").Replace(WatchDiff.MarkEnd.ToString(), "");

    private void Copy(Func<WatchNotifyEntry, string> pick, string what)
    {
        if (LogList.SelectedItem is not Row r) { RetroMessage.Show(this, "コピーする通知を、一覧から選んでください。", "ウォッチの通知履歴"); return; }
        var text = pick(r.Entry);
        if (text.Length == 0) { DetailHead.Text = $"この通知には、コピーできる{what}がありません。"; return; }
        try
        {
            Clipboard.SetText(text);
            DetailHead.Text = $"{what}をコピーしました。";
        }
        catch (Exception ex) { Program.LogIgnored("WatchNotifyLogWindow.Copy", ex); DetailHead.Text = "コピーできませんでした。"; }
    }

    private void CopyValue_Click(object s, RoutedEventArgs e) => Copy(x => Raw(x.After), "値");
    private void CopyBefore_Click(object s, RoutedEventArgs e) => Copy(x => Raw(x.Before), "前の値");
    private void CopyUrl_Click(object s, RoutedEventArgs e) => Copy(x => x.Url, "URL");
    private void CopyDetail_Click(object s, RoutedEventArgs e) => Copy(_ => DetailBox.Text, "詳細");

    private void Settings_Click(object s, RoutedEventArgs e) => SubWindow.Open(new WatchNotifySettingsWindow { Owner = this });

    private void Clear_Click(object s, RoutedEventArgs e)
    {
        if (WatchNotifyLog.Count == 0) return;
        if (!RetroMessage.Show(this, "通知の履歴をすべて消去しますか？（ウォッチの変更履歴は消えません）", "ウォッチの通知履歴", true)) return;
        WatchNotifyLog.Clear();
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
