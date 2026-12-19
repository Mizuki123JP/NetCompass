using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>ウォッチの名前と確認間隔を決める小さな画面（追加するとき・あとで変更するとき）</summary>
public partial class WatchAddWindow : Window
{
    /// <summary>確認間隔の選択肢（分）</summary>
    public static readonly (int Minutes, string Text)[] Intervals =
    {
        (1, "1分ごと"), (5, "5分ごと"), (15, "15分ごと"), (30, "30分ごと"), (60, "1時間ごと"),
        (180, "3時間ごと"), (360, "6時間ごと"), (720, "12時間ごと"), (1440, "1日ごと"),
    };

    /// <summary>「分単位で指定」の選択肢の印（Tag）</summary>
    private const int CustomTag = -1;

    public string ResultLabel { get; private set; } = "";
    public int ResultInterval { get; private set; } = 30;

    public string ResultCondition { get; private set; } = "";
    public string ResultConditionValue { get; private set; } = "";
    public string ResultConditionValue2 { get; private set; } = "";

    /// <param name="caption">画面のタイトル</param>
    /// <param name="page">監視するページ（表示用）</param>
    /// <param name="label">名前の初期値</param>
    /// <param name="intervalMinutes">間隔の初期値（分）</param>
    /// <param name="value">いまの値（空なら欄ごと隠す）</param>
    public WatchAddWindow(string caption, string page, string label, int intervalMinutes, string? value,
        bool wholePage, string condition = "", string conditionValue = "", string conditionValue2 = "")
    {
        InitializeComponent();
        var conditions = new List<(string Type, string Text)> { (WatchCondition.Any, "変化したら") };
        // ページ全体では、どの数値を見るか決められないので、数値の条件は出さない
        if (!wholePage)
        {
            conditions.Add((WatchCondition.AtMost, "数値が指定以下になったら"));
            conditions.Add((WatchCondition.AtLeast, "数値が指定以上になったら"));
            conditions.Add((WatchCondition.Range, "数値が範囲内になったら"));
            conditions.Add((WatchCondition.DropPercent, "前回の値から○%以上下がったら"));
        }
        conditions.Add((WatchCondition.Appears, "言葉が現れたら"));
        conditions.Add((WatchCondition.Disappears, "言葉が消えたら"));
        foreach (var (type, t) in conditions) ConditionBox.Items.Add(new ComboBoxItem { Content = t, Tag = type });
        ConditionBox.SelectedIndex = Math.Max(0, conditions.FindIndex(c => c.Type == condition));
        ConditionValueBox.Text = conditionValue;
        ConditionValue2Box.Text = conditionValue2;
        Title = caption;
        PageText.Text = "ページ: " + page;
        PageText.ToolTip = page;
        NameBox.Text = label;
        foreach (var (m, t) in Intervals) IntervalBox.Items.Add(new ComboBoxItem { Content = t, Tag = m });
        // 1分きざみで自由に決められるように、最後に「分単位で指定」を置く
        var custom = new ComboBoxItem { Content = "分単位で指定", Tag = CustomTag };
        IntervalBox.Items.Add(custom);
        if (Intervals.Any(i => i.Minutes == intervalMinutes))
        {
            foreach (ComboBoxItem it in IntervalBox.Items)
                if (it.Tag is int m && m == intervalMinutes) IntervalBox.SelectedItem = it;
        }
        else
        {
            // 一覧にない間隔（前に分単位で決めた値など）は、指定欄にその値を入れて開く
            MinutesBox.Text = WatchStore.ClampInterval(intervalMinutes).ToString();
            IntervalBox.SelectedItem = custom;
        }
        if (value == null)
        {
            ValueLabel.Visibility = Visibility.Collapsed;
            ValueBox.Parent.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        }
        else ValueBox.Text = value.Length == 0 ? "(空)" : value;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    public static string FormatInterval(int minutes)
    {
        foreach (var (m, t) in Intervals) if (m == minutes) return t;
        if (minutes % 1440 == 0) return $"{minutes / 1440}日ごと";
        if (minutes % 60 == 0) return $"{minutes / 60}時間ごと";
        return $"{minutes}分ごと";
    }

    private string SelectedCondition => ConditionBox.SelectedItem is ComboBoxItem { Tag: string t } ? t : "";

    private void Condition_Changed(object s, SelectionChangedEventArgs e)
    {
        if (ConditionPanel == null) return;
        string type = SelectedCondition;
        ConditionPanel.Visibility = type.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool range = type == WatchCondition.Range;
        bool drop = type == WatchCondition.DropPercent;
        ConditionRangeSeparator.Visibility = range ? Visibility.Visible : Visibility.Collapsed;
        ConditionSecondPanel.Visibility = range ? Visibility.Visible : Visibility.Collapsed;
        ConditionSuffix.Text = drop ? "%以上下落" : "";
        ConditionValueBox.ToolTip = range ? "範囲の下限値" : drop ? "下落率（%）" : "条件の数値、または言葉";
    }

    private bool IsCustom => IntervalBox.SelectedItem is ComboBoxItem { Tag: int t } && t == CustomTag;

    private void Interval_Changed(object s, SelectionChangedEventArgs e)
    {
        if (CustomPanel == null) return;   // 画面を組み立てている最中
        CustomPanel.Visibility = IsCustom ? Visibility.Visible : Visibility.Collapsed;
        if (IsCustom && IsLoaded)
        {
            if (MinutesBox.Text.Length == 0) MinutesBox.Text = "10";
            MinutesBox.Focus();
            MinutesBox.SelectAll();
        }
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { NameBox.Focus(); return; }
        int minutes;
        if (IsCustom)
        {
            if (!int.TryParse(MinutesBox.Text.Trim(), out minutes) || minutes < WatchStore.MinIntervalMinutes || minutes > WatchStore.MaxIntervalMinutes)
            {
                RetroMessage.Show(this, $"確認する間隔は、{WatchStore.MinIntervalMinutes}〜{WatchStore.MaxIntervalMinutes} 分（最大7日）の整数で指定してください。", "ウォッチ");
                MinutesBox.Focus();
                MinutesBox.SelectAll();
                return;
            }
        }
        else minutes = IntervalBox.SelectedItem is ComboBoxItem { Tag: int m } ? m : 30;
        var type = SelectedCondition;
        var text = type.Length == 0 ? "" : ConditionValueBox.Text.Trim();
        var text2 = type == WatchCondition.Range ? ConditionValue2Box.Text.Trim() : "";
        bool numeric = WatchCondition.IsNumeric(type);
        bool valid = type.Length == 0;
        if (type is WatchCondition.AtMost or WatchCondition.AtLeast)
            valid = WatchCondition.TryParseNumber(text, out _);
        else if (type == WatchCondition.Range)
            valid = WatchCondition.TryParseNumber(text, out var min) && WatchCondition.TryParseNumber(text2, out var max) && min <= max;
        else if (type == WatchCondition.DropPercent)
            valid = WatchCondition.TryParseNumber(text, out var percent) && percent > 0 && percent <= 100;
        else if (type is WatchCondition.Appears or WatchCondition.Disappears)
            valid = text.Length > 0;

        if (!valid)
        {
            string message = type == WatchCondition.Range
                ? "範囲の下限値と上限値を入力してください。下限値は上限値以下にしてください。"
                : type == WatchCondition.DropPercent
                    ? "下落率は 0 より大きく、100 以下の数値で入力してください。"
                    : numeric ? "条件の数値を入力してください。" : "条件の言葉を入力してください。";
            RetroMessage.Show(this, message, "ウォッチ");
            if (type == WatchCondition.Range && text.Length > 0) ConditionValue2Box.Focus();
            else ConditionValueBox.Focus();
            return;
        }
        ResultCondition = type;
        ResultConditionValue = text;
        ResultConditionValue2 = text2;
        ResultLabel = name.Length > 200 ? name.Substring(0, 200) : name;
        ResultInterval = minutes;
        DialogResult = true;
    }
}
