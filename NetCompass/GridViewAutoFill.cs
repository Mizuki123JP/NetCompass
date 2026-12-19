using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetCompass;

/// <summary>
/// 一覧（ListView ＋ GridView）の一番右の列を、余った幅いっぱいまで伸ばす（右端に空白ができないように）。
/// 列の幅の合計が足りているときは、もとの幅のまま（横にスクロールする）。
/// ControlStyle.xaml の ListView の既定スタイルで、すべての一覧に付けている。
/// </summary>
public static class GridViewAutoFill
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(GridViewAutoFill), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject o) => (bool)o.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject o, bool value) => o.SetValue(EnabledProperty, value);

    private sealed class State
    {
        public GridViewColumn? Column;
        public double BaseWidth = double.NaN;   // 画面を作ったときの、一番右の列の幅（これより狭くはしない）
    }

    private static readonly ConditionalWeakTable<ListView, State> States = new();

    // 行の枠（左右1px ずつ）と、スクロールバーが出入りしたときの揺れを避けるための余裕
    private const double Slack = 4;

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListView lv) return;
        lv.Loaded -= OnLoaded;
        lv.SizeChanged -= OnSizeChanged;
        lv.RemoveHandler(ScrollViewer.ScrollChangedEvent, (ScrollChangedEventHandler)OnScrollChanged);
        if (e.NewValue is not true) return;
        lv.Loaded += OnLoaded;
        lv.SizeChanged += OnSizeChanged;
        lv.AddHandler(ScrollViewer.ScrollChangedEvent, (ScrollChangedEventHandler)OnScrollChanged);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Fit((ListView)sender);

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e) => Fit((ListView)sender);

    private static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0 || e.ExtentWidthChange != 0) Fit((ListView)sender);
    }

    private static void Fit(ListView lv)
    {
        if (lv.View is not GridView gv || gv.Columns.Count == 0) return;
        var sv = FindScrollViewer(lv);
        if (sv == null || sv.ViewportWidth <= 0) return;

        var state = States.GetOrCreateValue(lv);
        var last = gv.Columns[gv.Columns.Count - 1];
        if (!ReferenceEquals(state.Column, last))
        {
            state.Column = last;
            state.BaseWidth = double.IsNaN(last.Width) ? last.ActualWidth : last.Width;
        }

        double others = 0;
        for (int i = 0; i < gv.Columns.Count - 1; i++)
        {
            var c = gv.Columns[i];
            others += c.ActualWidth > 0 ? c.ActualWidth : (double.IsNaN(c.Width) ? 0 : c.Width);
        }

        double target = Math.Max(state.BaseWidth, sv.ViewportWidth - others - Slack);
        double current = double.IsNaN(last.Width) ? last.ActualWidth : last.Width;
        if (Math.Abs(current - target) > 0.5) last.Width = target;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var found = FindScrollViewer(child);
            if (found != null) return found;
        }
        return null;
    }
}
