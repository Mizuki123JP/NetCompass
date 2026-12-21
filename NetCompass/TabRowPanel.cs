using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>
/// タブバーの並べ方を決める部品。
/// 多段タブがオフのときは、従来どおり横1列に並べる（StackPanel と同じ動き）。
/// オンのときは、幅に収まらないタブを次の段に折り返して、最大段数まで並べる。
/// 「＋」ボタンなど、タブ以外の部品は最後の段の末尾に置く。
/// </summary>
public class TabRowPanel : Panel
{
    // 単段のときのタブの最小・最大幅（タブの見た目側がこの値を参照する）
    private const double SingleMin = 110, SingleMax = 190;
    /// <summary>これより細いタブはファビコンだけにする／これ以上は細くしない／細いときの選択中タブ</summary>
    private const double CompactBelow = 60, Narrowest = 24, SelectedCompact = 56;

    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.RegisterAttached(
        "IsCompact", typeof(bool), typeof(TabRowPanel), new PropertyMetadata(false));
    public static bool GetIsCompact(DependencyObject d) => (bool)d.GetValue(IsCompactProperty);
    public static void SetIsCompact(DependencyObject d, bool v) => d.SetValue(IsCompactProperty, v);
    /// <summary>ピン留めしたタブの幅（見た目側の MinWidth / MaxWidth と同じ値）</summary>
    public const double PinnedWidth = 34;
    /// <summary>多段のとき、1段おきに右へずらす量</summary>
    private const double RowIndent = 20;

    private static DependencyProperty Reg<T>(string name, T def, bool affectsMeasure = true,
        PropertyChangedCallback? changed = null)
        => DependencyProperty.Register(name, typeof(T), typeof(TabRowPanel),
            new FrameworkPropertyMetadata(def,
                affectsMeasure ? FrameworkPropertyMetadataOptions.AffectsMeasure : FrameworkPropertyMetadataOptions.None,
                changed));

    /// <summary>多段にするか</summary>
    public static readonly DependencyProperty MultiRowProperty = Reg("MultiRow", false, true, (d, _) =>
    {
        var p = (TabRowPanel)d;
        p.ItemMaxWidth = p.MultiRow ? double.PositiveInfinity : SingleMax;
    });
    /// <summary>最大段数</summary>
    public static readonly DependencyProperty MaxRowsProperty = Reg("MaxRows", 3);
    /// <summary>タブの幅（通常時）</summary>
    public static readonly DependencyProperty TabWidthProperty = Reg("TabWidth", 150.0);
    /// <summary>タブの最小幅（段数が上限を超えたとき、ここまで細くして収める）</summary>
    public static readonly DependencyProperty TabMinWidthProperty = Reg("TabMinWidth", 80.0);
    /// <summary>満杯の段のタブを幅いっぱいに広げるか</summary>
    public static readonly DependencyProperty StretchProperty = Reg("Stretch", true);
    /// <summary>選択したタブのある段を一番下に回すか</summary>
    public static readonly DependencyProperty SelectedRowToBottomProperty = Reg("SelectedRowToBottom", false);

    // タブの見た目（Border）が参照する幅の制限。多段のときは、このパネルが幅を決めるので制限を外す
    public static readonly DependencyProperty ItemMinWidthProperty = Reg("ItemMinWidth", 0.0, false);
    public static readonly DependencyProperty ItemMaxWidthProperty = Reg("ItemMaxWidth", SingleMax, false);

    public bool MultiRow { get => (bool)GetValue(MultiRowProperty); set => SetValue(MultiRowProperty, value); }
    public int MaxRows { get => (int)GetValue(MaxRowsProperty); set => SetValue(MaxRowsProperty, value); }
    public double TabWidth { get => (double)GetValue(TabWidthProperty); set => SetValue(TabWidthProperty, value); }
    public double TabMinWidth { get => (double)GetValue(TabMinWidthProperty); set => SetValue(TabMinWidthProperty, value); }
    public bool Stretch { get => (bool)GetValue(StretchProperty); set => SetValue(StretchProperty, value); }
    public bool SelectedRowToBottom { get => (bool)GetValue(SelectedRowToBottomProperty); set => SetValue(SelectedRowToBottomProperty, value); }
    public double ItemMinWidth { get => (double)GetValue(ItemMinWidthProperty); set => SetValue(ItemMinWidthProperty, value); }
    public double ItemMaxWidth { get => (double)GetValue(ItemMaxWidthProperty); set => SetValue(ItemMaxWidthProperty, value); }

    // 段が上限を超えたときの、表示している最初の段（マウスホイールで動かす）
    private int _firstRow;
    private bool _ensureSelected;
    private int _totalRows = 1;

    /// <summary>次の配置のとき、選択中のタブが見える段まで表示位置を動かす</summary>
    public void EnsureSelectedVisible()
    {
        _ensureSelected = true;
        InvalidateMeasure();
    }

    /// <summary>段数が上限を超えているとき、表示する段をずらす。動かしたら true</summary>
    public bool ScrollRows(int delta)
    {
        int max = Math.Max(0, _totalRows - Math.Max(1, MaxRows));
        int next = Math.Clamp(_firstRow + delta, 0, max);
        if (next == _firstRow) return false;
        _firstRow = next;
        InvalidateMeasure();
        return true;
    }

    // 1回の配置結果
    private class Row { public List<UIElement> Items = new(); public double[] Widths = Array.Empty<double>(); }
    private List<Row> _rows = new();
    private double _rowHeight;

    private static bool IsTab(UIElement c) => c is ContentPresenter cp && cp.Content is BrowserTab;
    private static bool IsPinnedTab(UIElement c) => c is ContentPresenter { Content: BrowserTab { IsPinned: true } };
    private static bool IsHiddenTab(UIElement c) => c is ContentPresenter { Content: BrowserTab { IsGroupHidden: true } };
    private List<UIElement> _hidden = new();
    private static bool IsSelectedTab(UIElement c) => c is ContentPresenter { Content: BrowserTab { IsSelected: true } };

    // ───────── 単段（従来どおり） ─────────

    private double[] _singleWidths = Array.Empty<double>();

    private Size MeasureSingle(Size constraint)
    {
        var all = InternalChildren.Cast<UIElement>().ToList();
        var widths = new double[all.Count];
        var normal = new List<int>();
        double fixedW = 0, h = 0;
        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            if (IsTab(c) && !IsPinnedTab(c) && !IsHiddenTab(c)
                && c is not ContentPresenter { Content: BrowserTab { IsGroupHeaderCollapsed: true } })
            { normal.Add(i); continue; }
            SetIsCompact(c, false);
            c.Measure(inf);
            fixedW += widths[i] = c.DesiredSize.Width;
            h = Math.Max(h, c.DesiredSize.Height);
        }
        if (normal.Count > 0)
        {
            // 収まらないときは、全部を同じだけ細くする（細くなりすぎたらファビコンだけ）
            double room = double.IsInfinity(constraint.Width) ? SingleMax * normal.Count : constraint.Width - fixedW;
            double share = Math.Clamp(Math.Floor(room / normal.Count), Narrowest, SingleMax);
            double selected = share;
            if (share < SelectedCompact && normal.Count > 1 && normal.Any(i => IsSelectedTab(all[i])))
            {
                selected = SelectedCompact;
                share = Math.Max(Narrowest, Math.Floor((room - selected) / (normal.Count - 1)));
            }
            foreach (var i in normal)
            {
                var c = all[i];
                double limit = IsSelectedTab(c) ? selected : share;
                SetIsCompact(c, share < CompactBelow);
                c.Measure(new Size(limit, double.PositiveInfinity));
                widths[i] = share < CompactBelow ? limit : Math.Clamp(c.DesiredSize.Width, Math.Min(SingleMin, limit), limit);
                h = Math.Max(h, c.DesiredSize.Height);
            }
        }
        _singleWidths = widths;
        _rows = new();
        _totalRows = 1;
        _firstRow = 0;
        double total = widths.Sum();
        return new Size(double.IsInfinity(constraint.Width) ? total : Math.Min(total, constraint.Width), h);
    }

    private Size ArrangeSingle(Size final)
    {
        double x = 0;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            double w = i < _singleWidths.Length ? _singleWidths[i] : c.DesiredSize.Width;
            c.Arrange(new Rect(x, 0, w, Math.Max(final.Height, c.DesiredSize.Height)));
            x += w;
        }
        return final;
    }

    // ───────── 多段 ─────────

    /// <summary>タブ n 個を、幅 w のタブで並べたときの各段の個数（最後の段には「＋」ボタンの場所を空ける）</summary>
    /// <param name="lead">1段目の左端を占めるピン留めタブの幅の合計</param>
    /// <param name="indent">1段おきに右へずらす量（2段目・4段目…の分だけ幅を引く。1段目は引かない）</param>
    private static List<int> Pack(int n, double w, double avail, double extra, double lead, double indent)
    {
        var counts = new List<int>();
        int remaining = n;
        for (int r = 0; ; r++)
        {
            double a = avail - (r == 0 ? lead : 0) - (r % 2 == 1 ? indent : 0);
            int cap = Math.Max(1, (int)Math.Floor(a / w));
            int capLast = Math.Max(1, (int)Math.Floor((a - extra) / w));
            if (remaining <= capLast) { counts.Add(remaining); break; }
            // 残りが1段に入るのに「＋」の場所が足りないときは、1個だけ次の段に回して、＋が1人にならないようにする
            int take = remaining <= cap ? remaining - 1 : cap;
            counts.Add(take);
            remaining -= take;
        }
        return counts;
    }

    private Size MeasureMulti(Size constraint)
    {
        var tabs = new List<UIElement>();
        var pinned = new List<UIElement>();   // ピン留めしたタブ（1段目の左端に、小さく並べる）
        var extras = new List<UIElement>();
        _hidden = new();
        foreach (UIElement c in InternalChildren)
        {
            if (IsHiddenTab(c)) { c.Measure(new Size(0, 0)); _hidden.Add(c); continue; }   // 折りたたまれたグループのタブは場所を取らない
            if (IsPinnedTab(c)) pinned.Add(c);
            else (IsTab(c) ? tabs : extras).Add(c);
        }
        double lead = pinned.Count * PinnedWidth;

        double avail = double.IsInfinity(constraint.Width) || constraint.Width < 50 ? 800 : constraint.Width;
        int maxRows = Math.Max(1, MaxRows);

        // 「＋」など、タブ以外の部品の幅
        double extra = 0, extraH = 0;
        foreach (var e in extras)
        {
            e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            extra += e.DesiredSize.Width;
            extraH = Math.Max(extraH, e.DesiredSize.Height);
        }

        // 段数が上限に収まる一番広い幅を探す（広い方から細くしていく）
        double wMax = Math.Max(30, TabWidth);
        double wMin = Math.Min(wMax, Math.Max(30, TabMinWidth));
        double w = wMax;
        // 幅いっぱいに広げるときは、全段の右端に「＋」の幅を空けて、どの段も同じ列幅にする
        double packW = Stretch ? avail - extra : avail;
        double packExtra = Stretch ? 0 : extra;
        // ずらす段（2段目・4段目…）だけ、ずらす分の幅を引いて詰める。
        // 1段目の幅は引かない（引くと、2段目ができた途端に1段目の右端のタブまで2段目へ押し出されてしまう）
        List<int> PackRows(double width) => Pack(tabs.Count, width, packW, packExtra, lead, RowIndent);
        var counts = PackRows(w);
        while (counts.Count > maxRows && w > wMin)
        {
            w = Math.Max(wMin, w - 1);
            counts = PackRows(w);
        }

        // 最小幅でも段数が収まらないときは、さらに細くする（段の切り替えをしなくて済むように）
        while (counts.Count > maxRows && w > Narrowest)
        {
            w -= 1;
            counts = PackRows(w);
        }

        // その段で使える幅（ずらす段は、ずらす分だけ狭い）
        double RowAvail(int r) => packW - (r % 2 == 1 ? RowIndent : 0);

        // 各段に割り当てる
        var rows = new List<Row>();
        int idx = 0;
        for (int r = 0; r < counts.Count; r++)
        {
            var row = new Row();
            bool last = r == counts.Count - 1;
            if (r == 0) row.Items.AddRange(pinned);
            int lead0 = row.Items.Count;
            for (int k = 0; k < counts[r]; k++) row.Items.Add(tabs[idx++]);
            double slot = w;
            // 満杯の段（最後の段以外）は、余りを分け合って広げる（1段目はピン留めの分を除く）
            int normal = row.Items.Count - lead0;
            if (Stretch && !last && normal > 0) slot = (RowAvail(r) - (r == 0 ? lead : 0)) / normal;
            else if (Stretch && r > 0) slot = RowAvail(r) / Math.Max(1, (int)Math.Floor(RowAvail(r) / w));   // 2段以上のときの最後の段（満杯の段と同じ列の幅）
            row.Widths = row.Items.Select((_, i) => i < lead0 ? PinnedWidth : slot).ToArray();
            if (last) row.Items.AddRange(extras);   // 「＋」は最後の段の末尾
            rows.Add(row);
        }

        // 選択中のタブがある段を一番下へ（段を循環させる）
        if (SelectedRowToBottom && rows.Count > 1)
        {
            int sel = rows.FindIndex(r => r.Items.Any(IsSelectedTab));
            if (sel >= 0 && sel != rows.Count - 1)
            {
                var rotated = rows.Skip(sel + 1).Concat(rows.Take(sel + 1)).ToList();
                rows = rotated;
            }
        }

        // 段数が上限を超えるときは、表示する範囲だけを使う
        _totalRows = rows.Count;
        int selRow = rows.FindIndex(r => r.Items.Any(IsSelectedTab));
        if (_ensureSelected && selRow >= 0)
        {
            if (selRow < _firstRow) _firstRow = selRow;
            else if (selRow >= _firstRow + maxRows) _firstRow = selRow - maxRows + 1;
        }
        if (selRow >= 0) _ensureSelected = false;   // 新しいタブの部品がまだ無いうちは、次の配置まで持ち越す
        _firstRow = Math.Clamp(_firstRow, 0, Math.Max(0, rows.Count - maxRows));

        // 子を測る（段の高さは全段そろえる）
        double rowH = Math.Max(24, extraH);
        foreach (var row in rows)
            for (int i = 0; i < row.Items.Count; i++)
            {
                var c = row.Items[i];
                if (!IsTab(c)) continue;
                SetIsCompact(c, !IsPinnedTab(c) && row.Widths[i] < CompactBelow);
                c.Measure(new Size(row.Widths[i], double.PositiveInfinity));
                rowH = Math.Max(rowH, c.DesiredSize.Height);
            }

        _rows = rows;
        _rowHeight = rowH;
        int shown = Math.Min(maxRows, rows.Count);
        return new Size(avail, shown * rowH);
    }

    private Size ArrangeMulti(Size final)
    {
        int maxRows = Math.Max(1, MaxRows);
        foreach (var h in _hidden) h.Arrange(new Rect(0, 0, 0, 0));
        for (int r = 0; r < _rows.Count; r++)
        {
            var row = _rows[r];
            bool show = r >= _firstRow && r < _firstRow + maxRows;
            double y = (r - _firstRow) * _rowHeight;
            double x = r % 2 == 1 ? RowIndent : 0;   // 1段おきにずらす
            for (int i = 0; i < row.Items.Count; i++)
            {
                var c = row.Items[i];
                if (!show) { c.Arrange(new Rect(0, 0, 0, 0)); continue; }
                double cw = IsTab(c) ? row.Widths[i] : c.DesiredSize.Width;
                c.Arrange(new Rect(x, y, cw, _rowHeight));
                x += cw;
            }
        }
        return final;
    }

    protected override Size MeasureOverride(Size constraint)
        => MultiRow ? MeasureMulti(constraint) : MeasureSingle(constraint);

    protected override Size ArrangeOverride(Size final)
        => MultiRow ? ArrangeMulti(final) : ArrangeSingle(final);
}
