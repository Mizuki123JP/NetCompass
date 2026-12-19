using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace NetCompass;

/// <summary>表示 → テーマ → カスタム。色相環で色（角度=色相、中心からの距離=鮮やかさ）を選ぶ。選ぶとすぐ画面に反映する</summary>
public static class ThemeColorWindow
{
    private const int Size = 200;
    private const double Radius = Size / 2.0;

    /// <summary>OK なら true。キャンセル・×で閉じたときは、開く前のテーマと色に戻す</summary>
    public static bool Show(Window owner)
    {
        var d = App.Settings.Data;
        string oldTheme = ThemeManager.Current;
        double hue = d.CustomThemeHue, sat = d.CustomThemeSat;

        var win = new Window
        {
            Style = (Style)Application.Current.FindResource("NcWindow"),
            Title = "テーマの色",
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontSize = 12,
        };
        win.SetResourceReference(Window.BackgroundProperty, "C_EEF2F8");
        win.SetResourceReference(Window.FontFamilyProperty, "MainFont");

        var wheel = new Image { Source = CreateWheel(), Width = Size, Height = Size };
        var marker = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.Black, StrokeThickness = 2, Fill = Brushes.White, IsHitTestVisible = false };
        var canvas = new Canvas { Width = Size, Height = Size, Background = Brushes.Transparent, Cursor = Cursors.Cross };
        canvas.Children.Add(wheel);
        canvas.Children.Add(marker);

        void PlaceMarker()
        {
            double a = hue * Math.PI / 180, r = sat * Radius;
            Canvas.SetLeft(marker, Radius + Math.Cos(a) * r - 6);
            Canvas.SetTop(marker, Radius - Math.Sin(a) * r - 6);
        }

        void Pick(Point p)
        {
            double x = p.X - Radius, y = Radius - p.Y;
            hue = (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
            sat = Math.Min(1, Math.Sqrt(x * x + y * y) / Radius);
            PlaceMarker();
            ThemeManager.SetCustom(hue, sat);
            ThemeManager.Apply("Custom");
        }

        canvas.MouseLeftButtonDown += (_, e) =>
        {
            var p = e.GetPosition(canvas);
            if ((p - new Point(Radius, Radius)).Length > Radius) return;
            canvas.CaptureMouse();
            Pick(p);
        };
        canvas.MouseMove += (_, e) => { if (canvas.IsMouseCaptured) Pick(e.GetPosition(canvas)); };
        canvas.MouseLeftButtonUp += (_, _) => canvas.ReleaseMouseCapture();

        var ok = new Button { Content = "OK", MinWidth = 76, Height = 24, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => win.DialogResult = true;
        var cancel = new Button { Content = "キャンセル", MinWidth = 76, Height = 24, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var body = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        body.Children.Add(new TextBlock { Text = "色相環をクリックまたはドラッグして選びます", Margin = new Thickness(0, 0, 0, 10) });
        body.Children.Add(canvas);
        body.Children.Add(buttons);
        win.Content = body;

        PlaceMarker();
        ThemeManager.Apply("Custom");

        if (win.ShowDialog() == true)
        {
            d.CustomThemeHue = hue;
            d.CustomThemeSat = sat;
            return true;
        }
        ThemeManager.SetCustom(d.CustomThemeHue, d.CustomThemeSat);
        ThemeManager.Apply(oldTheme);
        return false;
    }

    private static BitmapSource CreateWheel()
    {
        const int px = Size * 2;   // 高DPIでも粗くならないように2倍で作る
        var data = new byte[px * px * 4];
        for (int y = 0; y < px; y++)
            for (int x = 0; x < px; x++)
            {
                double dx = x + 0.5 - px / 2.0, dy = px / 2.0 - y - 0.5;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double alpha = Math.Clamp(px / 2.0 - dist, 0, 1);   // 縁をなめらかに
                if (alpha <= 0) continue;
                double h = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
                double s = Math.Min(1, dist / (px / 2.0));
                double F(int n)
                {
                    double k = (n + h / 60) % 6;
                    return 1 - s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1));
                }
                int i = (y * px + x) * 4;
                data[i] = (byte)(F(1) * 255);
                data[i + 1] = (byte)(F(3) * 255);
                data[i + 2] = (byte)(F(5) * 255);
                data[i + 3] = (byte)(alpha * 255);
            }
        return BitmapSource.Create(px, px, 96, 96, PixelFormats.Bgra32, null, data, px * 4);
    }
}
