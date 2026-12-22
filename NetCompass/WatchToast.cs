using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>
/// ウォッチの通知。画面の右下に出る小さな最前面の通知（フォーカスは奪わない）。
/// 一定時間で自動で閉じる（マウスを乗せている間は閉じない）。NetCompass のウィンドウがすべて閉じたら、いっしょに閉じる
/// （ただし、通知領域に残ってウォッチを続けているときは閉じない。見ていない間の通知を見逃さないよう、表示も長めにする）。
/// 通知と同時に、タスクバーのボタンも点滅させる。
/// 本文の MarkStart ～ MarkEnd（WatchDiff）で囲まれた部分は、「変わったところ」として太字で見せる
/// </summary>
public sealed class WatchToast : Window
{
    private static readonly List<WatchToast> _open = new();
    private const double W = 460, Margin_ = 12;
    private const int ShowSeconds = 20;
    private const int ShowSecondsResident = 180;   // ウィンドウが1つも無いときは、席を外していることが多いので長めに出す

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly int _showSeconds = App.IsResident ? ShowSecondsResident : ShowSeconds;
    private int _left;

    public static void Notify(string title, string body, params (string Text, Action Run)[] actions)
    {
        try
        {
            while (_open.Count >= 4) _open[0].Close();   // 古いものから閉じて、積み上がりすぎないようにする
            WatchSound.Play();
            var t = new WatchToast(title, body, actions);
            _open.Add(t);
            t.Show();
            Flash();
        }
        catch (Exception ex) { Program.LogIgnored("WatchToast.Show", ex); }
    }

    private WatchToast(string title, string body, (string Text, Action Run)[] actions)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = W;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000; Top = -10000;   // 大きさが決まってから置く
        SetResourceReference(BackgroundProperty, "C_EEF2F8");
        SetResourceReference(FontFamilyProperty, "MainFont");
        FontSize = 12;
        _left = _showSeconds;

        var root = new Border { BorderThickness = new Thickness(1) };
        root.SetResourceReference(Border.BorderBrushProperty, "C_3F5273");

        var dock = new DockPanel();

        // タイトル行（タイトルバーと同じ色）
        var bar = new Border { Padding = new Thickness(6, 3, 3, 3) };
        bar.SetResourceReference(Border.BackgroundProperty, "TitleBarActive");
        DockPanel.SetDock(bar, Dock.Top);
        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tt = new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        tt.SetResourceReference(TextBlock.ForegroundProperty, "NcTitleFg");
        barGrid.Children.Add(tt);
        var close = new Button { Content = "×", Width = 20, Height = 18, Padding = new Thickness(0), Focusable = false, ToolTip = "閉じる" };
        if (Application.Current.TryFindResource("FlatButton") is Style fs) close.Style = fs;
        close.SetResourceReference(ForegroundProperty, "NcTitleFg");
        // ホバー中は明るい背景になるので、× は濃い色にする（白いタイトル文字のテーマでも見えるように）
        close.MouseEnter += (_, _) => close.SetResourceReference(ForegroundProperty, "C_26364F");
        close.MouseLeave += (_, _) => close.SetResourceReference(ForegroundProperty, "NcTitleFg");
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 1);
        barGrid.Children.Add(close);
        bar.Child = barGrid;
        dock.Children.Add(bar);

        // ボタン行
        if (actions.Length > 0)
        {
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6, 2, 6, 6) };
            DockPanel.SetDock(btns, Dock.Bottom);
            foreach (var (text, run) in actions)
            {
                var b = new Button { Content = text, Focusable = false };
                if (Application.Current.TryFindResource("DialogButton") is Style ds) b.Style = ds;
                var r = run;
                b.Click += (_, _) => { Close(); try { r(); } catch (Exception ex) { Program.LogIgnored("WatchToast.Action", ex); } };
                btns.Children.Add(b);
            }
            dock.Children.Add(btns);
        }

        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxHeight = 320, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 8, 10, 8) };
        FillBody(tb, body);
        tb.SetResourceReference(TextBlock.ForegroundProperty, "C_16233B");
        dock.Children.Add(tb);

        root.Child = dock;
        Content = root;

        ContentRendered += (_, _) => Reposition();
        Closed += (_, _) => { _timer.Stop(); _open.Remove(this); Reposition(); };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    /// <summary>本文を入れる。MarkStart ～ MarkEnd で囲まれた「変わったところ」は、太字の【 】で見せる</summary>
    private static void FillBody(TextBlock tb, string body)
    {
        int i = 0;
        while (i < body.Length)
        {
            int open = body.IndexOf(WatchDiff.MarkStart, i);
            if (open < 0) { tb.Inlines.Add(new Run(body.Substring(i))); break; }
            if (open > i) tb.Inlines.Add(new Run(body.Substring(i, open - i)));
            int close = body.IndexOf(WatchDiff.MarkEnd, open + 1);
            var mid = close < 0 ? body.Substring(open + 1) : body.Substring(open + 1, close - open - 1);
            tb.Inlines.Add(new Run("【" + mid + "】") { FontWeight = FontWeights.Bold });
            if (close < 0) break;
            i = close + 1;
        }
    }

    private void Tick()
    {
        // NetCompass のウィンドウが無くなったら、通知だけが残って終了を邪魔しないよう、すぐ閉じる（通知領域に残っているときは除く）
        if (!App.IsResident && !Application.Current.Windows.OfType<MainWindow>().Any() && !Application.Current.Windows.OfType<MiniViewWindow>().Any()) { Close(); return; }
        if (IsMouseOver) { _left = _showSeconds; return; }
        if (--_left <= 0) Close();
    }

    /// <summary>右下から順に積む（新しいものが下）</summary>
    private static void Reposition()
    {
        try
        {
            var work = SystemParameters.WorkArea;
            double y = work.Bottom - Margin_;
            for (int i = _open.Count - 1; i >= 0; i--)
            {
                var t = _open[i];
                double h = t.ActualHeight > 0 ? t.ActualHeight : 90;
                y -= h;
                t.Left = work.Right - W - Margin_;
                t.Top = y;
                y -= 6;
            }
        }
        catch (Exception ex) { Program.LogIgnored("WatchToast.Reposition", ex); }
    }

    // ───────── タスクバーの点滅 ─────────

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    private static void Flash()
    {
        try
        {
            var w = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(x => !x.IsActive && x.IsLoaded);
            if (w == null) return;
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            var fi = new FLASHWINFO { cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(), hwnd = h, dwFlags = 2 | 12, uCount = 3, dwTimeout = 0 };   // タスクバーのボタンを、前面に来るまで3回
            FlashWindowEx(ref fi);
        }
        catch (Exception ex) { Program.LogIgnored("WatchToast.Flash", ex); }
    }
}
