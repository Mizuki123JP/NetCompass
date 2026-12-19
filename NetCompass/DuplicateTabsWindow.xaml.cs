using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>同じアドレスのタブ1組分（アドレスの表示用の文字と、開いている順のタブ）</summary>
public sealed record DupGroup(string Url, List<BrowserTab> Tabs);

/// <summary>
/// 重複タブの整理画面。同じアドレスのタブをまとめて見せて、閉じるタブを選んでもらう。
/// ・自動では何も閉じない。チェック → 「選んだタブを閉じる」→ 確認、の順で、2回確かめてから閉じる
/// ・どのアドレスでも、タブを1つは必ず残す（全部にチェックは入れられない）
/// ・ピン留め・保護されたタブは、閉じる対象にできない
/// ・「このタブへ切り替え」で、閉じずに、すでに開いているそのタブへ移れる
/// 画面は選んだ結果を持つだけで、実際に閉じる・切り替えるのは MainWindow
/// </summary>
public partial class DuplicateTabsWindow : Window
{
    /// <summary>閉じると決まったタブ（OK で閉じたときだけ入る）</summary>
    public List<BrowserTab> ToClose { get; } = new();
    /// <summary>「このタブへ切り替え」で選ばれたタブ</summary>
    public BrowserTab? SwitchTo { get; private set; }

    private sealed record Row(DupGroup Group, BrowserTab Tab, CheckBox Box);
    private readonly List<Row> _rows = new();
    private bool _updating;

    public DuplicateTabsWindow(IReadOnlyList<DupGroup> groups, BrowserTab? current)
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        int extra = groups.Sum(g => g.Tabs.Count - 1);
        HeadText.Text = $"同じアドレスのタブが {groups.Count} 組（余分なタブは合わせて {extra} 個）あります。" +
                        "閉じたいタブにチェックを入れるか、「このタブへ切り替え」で、すでに開いているタブへ移れます。";
        foreach (var g in groups) AddGroup(g, current);
        UpdateCount();
    }

    private static bool IsLocked(BrowserTab t) => t.IsPinned || t.IsProtected;

    private void AddGroup(DupGroup g, BrowserTab? current)
    {
        GroupPanel.Children.Add(new TextBlock
        {
            Text = g.Url + "  （" + g.Tabs.Count + " 個）",
            FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 8, 0, 3), ToolTip = g.Url,
        });

        // 残すタブ：ピン留め・保護のタブがあればそれ、無ければ表示中のタブ、それも無ければ一番左
        var keep = g.Tabs.FirstOrDefault(IsLocked) ?? (current != null && g.Tabs.Contains(current) ? current : g.Tabs[0]);

        foreach (var t in g.Tabs)
        {
            var grid = new Grid { Margin = new Thickness(12, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var box = new CheckBox
            {
                Content = RowText(t, current),
                IsEnabled = !IsLocked(t),
                IsChecked = t != keep && !IsLocked(t),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            var row = new Row(g, t, box);
            _rows.Add(row);
            box.Checked += (_, _) => OnBoxChanged(row);
            box.Unchecked += (_, _) => UpdateCount();
            Grid.SetColumn(box, 0);

            var sw = new Button { Content = "このタブへ切り替え", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 0, 0, 0) };
            sw.SetResourceReference(StyleProperty, "DialogButton");
            sw.Click += (_, _) => { SwitchTo = t; DialogResult = true; };
            Grid.SetColumn(sw, 1);

            grid.Children.Add(box);
            grid.Children.Add(sw);
            GroupPanel.Children.Add(grid);
        }
    }

    private static string RowText(BrowserTab t, BrowserTab? current)
    {
        var title = string.IsNullOrWhiteSpace(t.Title) ? "（タイトルなし）" : t.Title;
        var marks = new List<string>();
        if (t == current) marks.Add("表示中");
        if (t.IsPinned) marks.Add("ピン留め");
        else if (t.IsProtected) marks.Add("保護");
        if (t.IsSleeping) marks.Add("休止中");
        return marks.Count == 0 ? title : title + "   [" + string.Join("・", marks) + "]";
    }

    /// <summary>チェックを入れたとき：そのアドレスのタブが全部チェックになるなら、取り消す（1つは残す）</summary>
    private void OnBoxChanged(Row row)
    {
        if (_updating) return;
        bool allChecked = _rows.Where(r => r.Group == row.Group).All(r => r.Box.IsChecked == true);
        if (allChecked)
        {
            _updating = true;
            row.Box.IsChecked = false;
            _updating = false;
            HintText.Text = "同じアドレスのタブは、1つは残します（全部は閉じられません）。";
        }
        UpdateCount();
    }

    private int CheckedCount => _rows.Count(r => r.Box.IsChecked == true);

    private void UpdateCount()
    {
        int n = CheckedCount;
        CloseSelectedBtn.Content = n > 0 ? $"選んだタブを閉じる({n})(_C)" : "選んだタブを閉じる(_C)";
        CloseSelectedBtn.IsEnabled = n > 0;
    }

    private void CloseSelected_Click(object s, RoutedEventArgs e)
    {
        var targets = _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Tab).ToList();
        if (targets.Count == 0) return;
        // クッション：選んだあとに、もう一度、個数を見せて確かめる（「いいえ」なら、この画面に戻る）
        var ok = RetroMessage.Show(this,
            $"{targets.Count} 個のタブを閉じます。よろしいですか？\n\n閉じたタブは「最近閉じたタブ」から開き直せます（直近 10 件まで）。",
            "重複タブの整理", confirm: true, defaultNo: true);
        if (!ok) return;
        ToClose.AddRange(targets);
        DialogResult = true;
    }

    private void Cancel_Click(object s, RoutedEventArgs e) => DialogResult = false;
}
