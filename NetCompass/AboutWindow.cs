using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NetCompass;

/// <summary>ヘルプ → バージョン情報 の画面</summary>
public static class AboutWindow
{
    public const string AppVersion = "v1.10.9";
    public const string Author = "Mizuki123_JP";
    public const string ContactMail = "ryingjing06@gmail.com";

    /// <summary>
    /// app.ico には 16〜256px の画像が入っている。BitmapImage で直接読むと先頭の 16px が選ばれて、
    /// 64px に引き伸ばされて粗くなるので、いちばん大きい画像を選んで読む（縮小は高品質）
    /// </summary>
    private static BitmapSource LoadLargestIconFrame()
    {
        var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/app.ico"),
            BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
    }

    // Noa（ハトのドット絵 10x9）。Mascot.cs の SVG（立ちポーズ）と同じ絵。x, y, 幅, 色
    private static readonly (int X, int Y, int W, string C)[] NoaDots =
    {
        (1, 2, 3, "#a2a2a2"), (1, 3, 1, "#000000"), (2, 3, 2, "#a2a2a2"), (1, 4, 8, "#a2a2a2"),
        (2, 5, 1, "#306eb6"), (3, 5, 1, "#5087c7"), (4, 5, 3, "#a2a2a2"), (7, 5, 2, "#6c6c6c"),
        (2, 6, 3, "#a2a2a2"), (5, 6, 2, "#6c6c6c"), (7, 6, 1, "#a2a2a2"),
        (4, 7, 3, "#a2a2a2"), (6, 8, 1, "#f4a13a"),
    };

    private static FrameworkElement BuildNoa()
    {
        var canvas = new Canvas { Width = 10, Height = 9 };
        RenderOptions.SetEdgeMode(canvas, EdgeMode.Aliased);
        foreach (var (x, y, w, c) in NoaDots)
        {
            var r = new System.Windows.Shapes.Rectangle { Width = w, Height = 1, Fill = (Brush)new BrushConverter().ConvertFromString(c)! };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            canvas.Children.Add(r);
        }
        return new Viewbox
        {
            Child = canvas,
            Width = 30, Height = 27,   // 3倍表示
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 16, 0),
            ToolTip = Mascot.Name,
            SnapsToDevicePixels = true,
        };
    }

    public static void Show(Window? owner)
    {
        var app = Application.Current;
        var win = new Window
        {
            Style = (Style)app.FindResource("NcWindow"),
            Title = "バージョン情報",
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 320,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            FontSize = 12,
        };

        win.SetResourceReference(Window.BackgroundProperty, "C_EEF2F8");
        win.SetResourceReference(Window.FontFamilyProperty, "MainFont");   // テーマに追従させる（固定色にしない）
        // 下に Noa の分の余白をあける
        var body = new StackPanel { Margin = new Thickness(28, 22, 28, 44), HorizontalAlignment = HorizontalAlignment.Center };

        try
        {
            var icon = new Image
            {
                Source = LoadLargestIconFrame(),
                Width = 64, Height = 64,
                Margin = new Thickness(0, 0, 0, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            body.Children.Add(icon);
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("AboutWindow.Show", ignoredEx1); /* アイコンが読めなくても画面は出す */ }

        TextBlock Line(string t, double size = 12, FontWeight? w = null, double bottom = 4) => new()
        {
            Text = t, FontSize = size, FontWeight = w ?? FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, bottom),
        };

        body.Children.Add(Line("NetCompass", 20, FontWeights.Bold, 2));
        body.Children.Add(Line(AppVersion, 12, null, 10));
        body.Children.Add(Line("© 2026 " + Author));

        var mail = new Hyperlink(new Run(ContactMail)) { NavigateUri = new Uri("mailto:" + ContactMail) };
        mail.RequestNavigate += (_, ev) =>
        {
            try { Process.Start(new ProcessStartInfo(ev.Uri.AbsoluteUri) { UseShellExecute = true }); } catch (Exception ignoredEx2) { Program.LogIgnored("AboutWindow.Show", ignoredEx2); }
            ev.Handled = true;
        };
        var contact = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        contact.Inlines.Add(new Run("問い合わせ ("));
        contact.Inlines.Add(mail);
        contact.Inlines.Add(new Run(")"));
        body.Children.Add(contact);

        var ok = new Button { Content = "OK", Style = (Style)app.FindResource("DialogButton"), IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => win.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 6, 8, 6) };
        buttons.Children.Add(ok);
        var bar = new Border { Style = (Style)app.FindResource("Band"), Child = buttons };

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        var stage = new Grid();
        stage.Children.Add(body);
        stage.Children.Add(BuildNoa());   // 下のボタン帯の上にとまる（居るだけ）
        root.Children.Add(stage);
        win.Content = root;
        SubWindow.Open(win);
    }
}
