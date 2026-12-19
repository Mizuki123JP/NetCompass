using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>
/// リンクバー（お気に入り）の並べ方。横1列に並べ、幅に収まらないものは隠す。
/// 隠した件数は HiddenCount で分かり、「»」ボタンの一覧に出す
/// </summary>
public class FavBarPanel : Panel
{
    private int _visible;
    public int HiddenCount { get; private set; }
    public event Action? HiddenCountChanged;

    protected override Size MeasureOverride(Size avail)
    {
        double x = 0, h = 0;
        int vis = 0;
        bool full = false;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(double.PositiveInfinity, avail.Height));
            if (!full && x + c.DesiredSize.Width <= avail.Width + 0.5)
            {
                x += c.DesiredSize.Width;
                h = Math.Max(h, c.DesiredSize.Height);
                vis++;
            }
            else full = true;
        }
        _visible = vis;
        return new Size(x, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            if (i < _visible)
            {
                c.Arrange(new Rect(x, (final.Height - c.DesiredSize.Height) / 2, c.DesiredSize.Width, c.DesiredSize.Height));
                x += c.DesiredSize.Width;
            }
            else c.Arrange(new Rect(final.Width + 10000, 0, c.DesiredSize.Width, c.DesiredSize.Height));   // 見えない所へ
        }
        int hidden = InternalChildren.Count - _visible;
        if (hidden != HiddenCount)
        {
            HiddenCount = hidden;
            Dispatcher.BeginInvoke(new Action(() => HiddenCountChanged?.Invoke()));
        }
        return final;
    }
}
