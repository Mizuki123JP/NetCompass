using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace NetCompass;

/// <summary>クイックコマンドの項目名を、一致した部分（Hit）と、そうでない部分に分けた1区切り</summary>
public sealed record PaletteTitleRun(string Text, bool Hit);

/// <summary>
/// クイックコマンドの一覧で、項目名の中の、検索した言葉に当たった部分を目立たせるための部品。
/// TextBlock に Runs を結びつけると、区切りごとの Run に作り直す（Hit は太字＋半透明のオレンジの背景。
/// 文字の色は変えないので、選択中の行の色や、テーマの色のままで読める）。Runs が空のときは、もとの Text のまま
/// </summary>
public static class PaletteText
{
    public static readonly DependencyProperty RunsProperty = DependencyProperty.RegisterAttached(
        "Runs", typeof(IReadOnlyList<PaletteTitleRun>), typeof(PaletteText), new PropertyMetadata(null, OnRunsChanged));

    public static IReadOnlyList<PaletteTitleRun>? GetRuns(DependencyObject d) => (IReadOnlyList<PaletteTitleRun>?)d.GetValue(RunsProperty);
    public static void SetRuns(DependencyObject d, IReadOnlyList<PaletteTitleRun>? value) => d.SetValue(RunsProperty, value);

    private static readonly Brush HitBackground = MakeHitBackground();
    private static Brush MakeHitBackground()
    {
        var b = new SolidColorBrush(Color.FromArgb(80, 255, 170, 0));
        b.Freeze();
        return b;
    }

    private static void OnRunsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb || e.NewValue is not IReadOnlyList<PaletteTitleRun> runs || runs.Count == 0) return;
        tb.Inlines.Clear();
        foreach (var r in runs)
        {
            var run = new Run(r.Text);
            if (r.Hit) { run.FontWeight = FontWeights.Bold; run.Background = HitBackground; }
            tb.Inlines.Add(run);
        }
    }
}
