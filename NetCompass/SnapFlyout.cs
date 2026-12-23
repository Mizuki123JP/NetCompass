using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>
/// 最大化ボタンにマウスを乗せると出る、分割配置のメニュー。選んだ場所へウィンドウを移動する。
/// 見た目はテーマに合わせる（NetCompass の配色、Windows 2000 / 8.1 / 10 風）
/// </summary>
internal static class SnapFlyout
{
    // 1 つの配置の中の区画（作業領域に対する割合：左, 上, 幅, 高さ）
    private static readonly Rect[][] Layouts =
    {
        new[] { new Rect(0, 0, .5, 1), new Rect(.5, 0, .5, 1) },
        new[] { new Rect(0, 0, .5, 1), new Rect(.5, 0, .5, .5), new Rect(.5, .5, .5, .5) },
        new[] { new Rect(0, 0, 2.0 / 3, 1), new Rect(2.0 / 3, 0, 1.0 / 3, 1) },
        new[] { new Rect(0, 0, 1.0 / 3, 1), new Rect(1.0 / 3, 0, 1.0 / 3, 1), new Rect(2.0 / 3, 0, 1.0 / 3, 1) },
        new[] { new Rect(0, 0, 1, .5), new Rect(0, .5, 1, .5) },
        new[] { new Rect(0, 0, .5, .5), new Rect(.5, 0, .5, .5), new Rect(0, .5, .5, .5), new Rect(.5, .5, .5, .5) },
    };

    private sealed record Look(Brush Back, Brush Edge, double EdgeW, double Radius, Brush Tile, Brush TileEdge,
        Brush Hover, Brush HoverEdge, double TileRadius, bool Shadow);

    private static Brush B(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    private static Brush G(string top, string bottom) => new LinearGradientBrush(
        (Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90);

    private static Look CurrentLook()
    {
        if (ThemeManager.CurrentAccent is { } accent)
        {
            var a = B("#" + accent);
            return App.Settings.Data.MetroWin10Caption
                ? new(B("#F2F2F2"), B("#A0A0A0"), 1, 0, B("#CCCCCC"), B("#999999"), a, a, 0, true)      // Windows 10 風
                : new(B("#FFFFFF"), a, 3, 0, B("#E6E6E6"), B("#E6E6E6"), a, a, 0, false);              // Windows 8.1 風
        }
        if (ThemeManager.Current is "Classic" or "Win2000")
            return new(B("#D4D0C8"), B("#404040"), 1, 0, B("#FFFFFF"), B("#808080"), B("#0A246A"), B("#000000"), 0, false);
        // そのほかのテーマは、NetCompass のメニューや帯と同じ色で、角のない平らな形にする
        Brush R(string hex) => Application.Current.TryFindResource("C_" + hex) as Brush ?? B("#" + hex);
        return new(R("EEF2F8"), R("7F8FA9"), 1, 0, R("FFFFFF"), R("7F8FA9"), R("DCE8F8"), R("3C6FB4"), 0, false);
    }

    public static void Attach(Window w)
    {
        if (w.Template?.FindName("MaxBtn", w) is not Button max) return;
        ToolTipService.SetIsEnabled(max, false);   // ツールチップは分割メニューと重なるので出さない

        var popup = new Popup { PlacementTarget = max, Placement = PlacementMode.Custom, AllowsTransparency = true, StaysOpen = true };
        popup.CustomPopupPlacementCallback = (size, target, _) => new[]
        {
            new CustomPopupPlacement(new Point((target.Width - size.Width) / 2, target.Height), PopupPrimaryAxis.Horizontal),
        };

        // 乗せて少し待つと開く。ボタンからもメニューからも離れたら、少し待って閉じる
        var open = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        int away = 0;
        void Close() { open.Stop(); watch.Stop(); popup.IsOpen = false; }

        open.Tick += (_, _) =>
        {
            open.Stop();
            if (!max.IsMouseOver || !max.IsVisible) return;
            popup.Child = Build(w, CurrentLook(), Close);
            popup.IsOpen = true;
            away = 0;
            watch.Start();
        };
        watch.Tick += (_, _) =>
        {
            away = max.IsMouseOver || popup.Child?.IsMouseOver == true ? 0 : away + 1;
            if (away >= 4) Close();
        };
        max.MouseEnter += (_, _) => { if (!popup.IsOpen) open.Start(); };
        max.MouseLeave += (_, _) => open.Stop();
        max.Click += (_, _) => Close();
        w.Deactivated += (_, _) => Close();
        w.StateChanged += (_, _) => Close();
        w.LocationChanged += (_, _) => Close();
        w.Closed += (_, _) => Close();
    }

    private static FrameworkElement Build(Window w, Look look, Action close)
    {
        const double cw = 100, ch = 68;
        var panel = new UniformGrid { Columns = 2 };
        foreach (var layout in Layouts)
        {
            var canvas = new Canvas { Width = cw, Height = ch, Margin = new Thickness(5) };
            foreach (var zone in layout)
            {
                var tile = new Border
                {
                    Width = zone.Width * cw - 3, Height = zone.Height * ch - 3, Background = look.Tile,
                    BorderBrush = look.TileEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(look.TileRadius),
                };
                tile.MouseEnter += (_, _) => { tile.Background = look.Hover; tile.BorderBrush = look.HoverEdge; };
                tile.MouseLeave += (_, _) => { tile.Background = look.Tile; tile.BorderBrush = look.TileEdge; };
                tile.MouseLeftButtonUp += (_, e) => { e.Handled = true; close(); Snap(w, zone); };
                Canvas.SetLeft(tile, zone.X * cw);
                Canvas.SetTop(tile, zone.Y * ch);
                canvas.Children.Add(tile);
            }
            panel.Children.Add(canvas);
        }
        var stack = new StackPanel();
        // 本体のウィンドウでは、「MiniViewで表示」も同じメニューの上の段に入れる
        if (w is MainWindow main)
        {
            string? why = main.CaptionMiniViewBlocked();
            var mini = new Button { Content = "MiniViewで表示", IsEnabled = why == null, ToolTip = why, Margin = new Thickness(5, 0, 5, 5), Padding = new Thickness(10, 4, 10, 4) };
            mini.SetResourceReference(FrameworkElement.StyleProperty, "DialogButton");
            ToolTipService.SetShowOnDisabled(mini, true);
            mini.Click += (_, _) => { close(); main.CaptionOpenMiniView(); };
            stack.Children.Add(mini);
        }
        stack.Children.Add(panel);
        var box = new Border
        {
            Child = stack, Padding = new Thickness(5), Background = look.Back, BorderBrush = look.Edge,
            BorderThickness = new Thickness(look.EdgeW), CornerRadius = new CornerRadius(look.Radius), Cursor = Cursors.Arrow,
        };
        if (look.Shadow) box.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35 };
        // 影が切れないように、外側に余白を取る
        return new Border { Child = box, Padding = new Thickness(look.Shadow ? 8 : 0), Background = Brushes.Transparent };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT r, int size);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private static void Snap(Window w, Rect zone)
    {
        if (w.WindowState != WindowState.Normal) w.WindowState = WindowState.Normal;
        // 元に戻す処理が終わってから移動する
        w.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                if (hwnd == IntPtr.Zero || NativeScreen.WorkRect(hwnd) is not { } work) return;
                // Windows 10 / 11 の見えない枠の分だけ外へ広げて、見た目のすき間をなくす
                double l = 0, t = 0, r = 0, b = 0;
                if (NativeScreen.WindowRect(hwnd) is { } wr && DwmGetWindowAttribute(hwnd, 9 /* EXTENDED_FRAME_BOUNDS */, out var f, Marshal.SizeOf<RECT>()) == 0)
                {
                    l = Math.Clamp(f.Left - wr.Left, 0, 20);
                    t = Math.Clamp(f.Top - wr.Top, 0, 20);
                    r = Math.Clamp(wr.Right - f.Right, 0, 20);
                    b = Math.Clamp(wr.Bottom - f.Bottom, 0, 20);
                }
                int x0 = (int)Math.Round(work.X + zone.X * work.Width), x1 = (int)Math.Round(work.X + zone.Right * work.Width);
                int y0 = (int)Math.Round(work.Y + zone.Y * work.Height), y1 = (int)Math.Round(work.Y + zone.Bottom * work.Height);
                SetWindowPos(hwnd, IntPtr.Zero, x0 - (int)l, y0 - (int)t, x1 - x0 + (int)(l + r), y1 - y0 + (int)(t + b),
                    0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */);
            }
            catch (Exception ex) { Program.LogOnly("SnapFlyout.Snap", ex); }
        });
    }
}
