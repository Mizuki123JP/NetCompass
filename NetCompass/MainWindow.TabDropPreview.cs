using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── タブのドラッグ中の目印（入る位置の縦線と、タブがよけるアニメーション） ─────────

    private Canvas? _dropCanvas;
    private Rectangle? _dropLine;
    private readonly List<FrameworkElement> _shiftedTabs = new();

    /// <summary>目印を出している移動先（Slot が null なら列の末尾）。目印が無いときは null</summary>
    private (BrowserTab Moving, (BrowserTab Target, bool After)? Slot)? _dropPlan;

    // 目印の位置で一度でもポインタを止めたか（通りがかっただけの移動先は、分割のときに使わない）
    private bool _dropRested;
    private int _dropIndex;
    private Point _restPoint;
    private long _restSince;

    private void TrackDropRest(int index, Point p)
    {
        long now = Environment.TickCount64;
        bool moved = _dropPlan == null || index != _dropIndex;
        if (moved) _dropRested = false;
        if (moved || (p - _restPoint).Length > 4) { _restPoint = p; _restSince = now; }
        else if (now - _restSince >= 200) _dropRested = true;
        _dropIndex = index;
    }

    /// <summary>その画面上の位置が、分割表示の案内（ページ側）の上か</summary>
    private bool IsOverSplitArea(TearPoint p)
    {
        if (SplitDropOverlay.Visibility != Visibility.Visible) return false;
        var at = SplitDropOverlay.PointFromScreen(new Point(p.X, p.Y));
        return new Rect(0, 0, SplitDropOverlay.ActualWidth, SplitDropOverlay.ActualHeight).Contains(at);
    }

    /// <summary>いまのテーマで、タブがよけるアニメーションを使うか（MetroUI と、それ以外で別々に覚える）</summary>
    private static bool TabDragAnimationOn
        => ThemeManager.IsMetro ? App.Settings.Data.TabDragAnimationMetro : App.Settings.Data.TabDragAnimation;

    /// <summary>タブの、ずらす前の本来の場所（TabBarGrid の座標）。並んでいないタブは null</summary>
    private (FrameworkElement Element, Rect Area)? TabSlot(BrowserTab tab)
    {
        if (TabList.ItemContainerGenerator.ContainerFromItem(tab) is not FrameworkElement { IsVisible: true, ActualWidth: > 0 } fe) return null;
        var at = fe.TranslatePoint(new Point(0, 0), TabBarGrid);
        if (fe.RenderTransform is TranslateTransform shift) at.X -= shift.X;   // よけている最中でも、判定の位置は変えない
        return (fe, new Rect(at, new Size(fe.ActualWidth, fe.ActualHeight)));
    }

    /// <summary>その位置にあるタブと、右半分かどうか（タブの無い所は null）</summary>
    private (BrowserTab Target, bool After)? FindDropSlot(Point p)
    {
        // タブより上（タブ欄の上のすき間やツールバー）や、左端の余白は、いちばん近いタブの位置とみなす
        var areas = _tabs.Select(TabSlot).Where(s => s != null).Select(s => s!.Value.Area).ToList();
        if (areas.Count > 0)
        {
            double top = areas.Min(a => a.Top), left = areas.Min(a => a.Left);
            if (p.Y <= top) p.Y = top + 1;
            if (p.X <= left) p.X = left + 1;
        }
        foreach (var t in _tabs)
            if (TabSlot(t) is { } s && s.Area.Contains(p)) return (t, p.X > s.Area.Left + s.Area.Width / 2);
        return null;
    }

    /// <summary>離すと入る位置を示す。置けないときは何も出さずに false</summary>
    private bool ShowDropPreview(BrowserTab moving, Point p)
    {
        if (moving.IsStealth != IsStealth) { ClearDropPreview(); return false; }
        var slot = FindDropSlot(p);
        int from = _tabs.IndexOf(moving);   // 別のウィンドウのタブは -1
        if (slot is { } x && x.Target.IsPinned != moving.IsPinned) { ClearDropPreview(); return from < 0; }

        int index = slot is { } a ? _tabs.IndexOf(a.Target) + (a.After ? 1 : 0) : moving.IsPinned ? PinnedCount : _tabs.Count;
        if (slot is { After: true, Target.Group: { Collapsed: true } cg })
            while (index < _tabs.Count && _tabs[index].Group == cg) index++;
        if (from >= 0 && (index == from || index == from + 1)) { ReturnShiftedTabs(); return true; }   // 並びが変わらない

        // 線は、入る位置の右隣のタブの左端。右隣が無ければ、左隣のタブの右端
        var next = index < _tabs.Count ? TabSlot(_tabs[index]) : null;
        var prev = index > 0 ? TabSlot(_tabs[index - 1]) : null;
        // 段の変わり目では、ポインタのある段に線を出す
        if (next != null && prev != null && slot is { After: true }) next = null;
        if (next == null && prev == null)
            prev = _tabs.Reverse().Select(TabSlot).FirstOrDefault(s => s != null);   // 末尾が折りたたまれているとき
        if ((next ?? prev) is not { } edge) { ClearDropPreview(); return true; }

        double lineX = next != null ? edge.Area.Left : edge.Area.Right;
        if (TabDragAnimationOn) lineX = MakeRoom(moving, from, index, edge.Area, lineX);
        else ResetTabShift(animate: false);
        ShowDropLine(lineX, edge.Area);
        TrackDropRest(index, p);
        _dropPlan = (moving, slot);
        return true;
    }

    private void ShowDropLine(double x, Rect tab)
    {
        if (_dropCanvas == null)
        {
            _dropLine = new Rectangle { Width = 3 };
            _dropLine.SetResourceReference(Shape.FillProperty, "C_3B82F6");
            _dropCanvas = new Canvas { IsHitTestVisible = false };
            Grid.SetColumnSpan(_dropCanvas, Math.Max(1, TabBarGrid.ColumnDefinitions.Count));
            Grid.SetRowSpan(_dropCanvas, Math.Max(1, TabBarGrid.RowDefinitions.Count));
            Panel.SetZIndex(_dropCanvas, 100);
            _dropCanvas.Children.Add(_dropLine);
            TabBarGrid.Children.Add(_dropCanvas);
        }
        _dropLine!.Height = tab.Height;
        Canvas.SetLeft(_dropLine, Math.Max(0, x - 1.5));
        Canvas.SetTop(_dropLine, tab.Top);
        _dropLine.Visibility = Visibility.Visible;
    }

    /// <summary>入る場所を空けるようにタブをずらし、線を引く位置を返す。
    /// 同じ段の中の並べ替えは、掴んだタブが入る先へ移り、間のタブが詰める。
    /// 別のウィンドウや別の段から来たときは、入る位置から右のタブが少しよける。
    /// 見た目をずらすだけで、並びは離すまで変えない</summary>
    private double MakeRoom(BrowserTab moving, int from, int index, Rect row, double lineX)
    {
        var shifts = new Dictionary<FrameworkElement, double>();
        bool SameRow(Rect r) => Math.Abs(r.Top - row.Top) < r.Height / 2;
        var own = from >= 0 ? TabSlot(moving) : null;

        if (own is { } me && SameRow(me.Area))
        {
            bool right = index > from;
            double moved = 0;
            for (int i = right ? from + 1 : index; i < (right ? index : from); i++)
            {
                if (TabSlot(_tabs[i]) is not { } s || !SameRow(s.Area)) continue;
                shifts[s.Element] = right ? -me.Area.Width : me.Area.Width;
                moved += s.Area.Width;
            }
            shifts[me.Element] = right ? moved : -moved;
            lineX = me.Area.Left + shifts[me.Element];
        }
        else
        {
            const double gap = 40;
            for (int i = index; i < _tabs.Count; i++)
                if (_tabs[i].IsPinned == moving.IsPinned && TabSlot(_tabs[i]) is { } s && SameRow(s.Area)) shifts[s.Element] = gap;
        }

        if (own is { } mine) shifts.TryAdd(mine.Element, 0);   // 薄くした表示を、あとで必ず戻せるようにする
        foreach (var fe in _shiftedTabs.Where(f => !shifts.ContainsKey(f)).ToList()) { ShiftTab(fe, 0, true); _shiftedTabs.Remove(fe); }
        foreach (var (fe, x) in shifts)
        {
            ShiftTab(fe, x, true);
            if (!_shiftedTabs.Contains(fe)) _shiftedTabs.Add(fe);
        }
        if (own is { } o) o.Element.Opacity = 0.5;   // 掴んでいるタブは薄くする
        return lineX;
    }

    private static void ShiftTab(FrameworkElement fe, double x, bool animate)
    {
        if (fe.RenderTransform is not TranslateTransform t || t.IsFrozen) fe.RenderTransform = t = new TranslateTransform();
        if (fe.Tag is double goal && goal == x && animate) return;   // 同じ行き先へ動いている途中
        fe.Tag = x;
        if (!animate) { t.BeginAnimation(TranslateTransform.XProperty, null); t.X = x; return; }
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
    }

    private void ResetTabShift(bool animate)
    {
        foreach (var fe in _shiftedTabs) { ShiftTab(fe, 0, animate); fe.Opacity = 1; }
        _shiftedTabs.Clear();
    }

    /// <summary>ドラッグ中に、元の位置の上へ戻るか、タブ欄から離れたとき：縦線を消して、ずらしたタブは滑らかに戻す（掴んだタブは薄いまま）</summary>
    private void ReturnShiftedTabs()
    {
        _dropPlan = null;
        if (_dropLine != null) _dropLine.Visibility = Visibility.Collapsed;
        if (!TabDragAnimationOn) { ResetTabShift(animate: false); return; }
        foreach (var fe in _shiftedTabs) ShiftTab(fe, 0, true);
    }

    /// <summary>縦線を消して、ずらしたタブをすぐ元に戻す</summary>
    private void ClearDropPreview()
    {
        _dropPlan = null;
        if (_dropLine != null) _dropLine.Visibility = Visibility.Collapsed;
        ResetTabShift(animate: false);
    }

    /// <summary>ポインタがウィンドウの外へ出たら目印を消す（タブを持っていないウィンドウは、タブ欄より下でも消す）</summary>
    private static void ClearDropPreviewsAwayFrom(TearPoint p, BrowserTab moving)
    {
        var under = TearRootWindow(TearWindowAt(p), 2 /* GA_ROOT */);
        foreach (var w in Application.Current.Windows.OfType<MainWindow>())
        {
            if (w.IsVisible && new System.Windows.Interop.WindowInteropHelper(w).Handle == under)
            {
                var at = w.TabBarGrid.PointFromScreen(new Point(p.X, p.Y));
                // タブ欄と、その上（ツールバーなど）では目印を残す。そこで離しても、目印の位置へ移る
                if (at.Y < 0)
                {
                    // ツールバーの上でも、左右の動きに合わせる。多段タブでは、掴んだタブの段のまま
                    if (w.TabSlot(moving) is { } own) at.Y = own.Area.Top + 1;
                    w.ShowDropPreview(moving, at);
                    continue;
                }
                if (at.Y < w.TabBarGrid.ActualHeight) continue;
                if (w._tabs.Contains(moving))
                {
                    // 分割表示の案内（ページ側）でも、止めて決めた位置はそのままにする。通りがかっただけなら戻す
                    if (!w._dropRested && w.IsOverSplitArea(p)) w.ReturnShiftedTabs();
                    continue;
                }
            }
            w.ReturnShiftedTabs();   // ドラッグはまだ続いているので、滑らかに戻す
        }
    }
}
