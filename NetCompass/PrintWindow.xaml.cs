using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Effects;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace NetCompass;

/// <summary>NetCompass オリジナルの印刷ダイアログ（右側に、印刷結果のプレビューを表示する）</summary>
public partial class PrintWindow : Window
{
    private readonly CoreWebView2 _core;

    /// <summary>「PDFとして保存」が押された</summary>
    public bool WantPdf { get; private set; }

    private const int MaxPreviewPages = 100;
    private readonly DispatcherTimer _rebuildTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _refitTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private PdfDocument? _pdf;
    private bool _ready;
    private bool _fit = true;       // 「幅に合わせる」の状態（拡大・縮小すると解除）
    private double _zoom = 0.6;
    private int _buildGen, _renderGen;

    public PrintWindow(CoreWebView2 core, string title = "印刷プレビュー")
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        Title = title;
        _core = core;
        try
        {
            using var server = new LocalPrintServer();
            foreach (var q in server.GetPrintQueues()) PrinterBox.Items.Add(q.FullName);
            string def = LocalPrintServer.GetDefaultPrintQueue().FullName;
            PrinterBox.SelectedItem = def;
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("PrintWindow.PrintWindow", ignoredEx1); }
        if (PrinterBox.SelectedIndex < 0 && PrinterBox.Items.Count > 0) PrinterBox.SelectedIndex = 0;

        _rebuildTimer.Tick += (_, _) => { _rebuildTimer.Stop(); _ = BuildPreviewAsync(); };
        _refitTimer.Tick += (_, _) => { _refitTimer.Stop(); if (_fit) ApplyFit(); _ = RenderPagesAsync(); };
        Loaded += (_, _) => { _ready = true; _ = BuildPreviewAsync(); };
        Closed += (_, _) => { _buildGen++; _renderGen++; _rebuildTimer.Stop(); _refitTimer.Stop(); _pdf = null; PagePanel.Children.Clear(); };
    }

    // ───────── 設定 ─────────

    /// <summary>画面の設定から印刷設定を作る（プレビューと印刷で共通）。倍率が不正なら null</summary>
    private CoreWebView2PrintSettings? MakeSettings()
    {
        if (!double.TryParse(ScaleBox.Text, out var scale) || scale < 10 || scale > 200) return null;
        var st = _core.Environment.CreatePrintSettings();
        st.Orientation = Landscape.IsChecked == true ? CoreWebView2PrintOrientation.Landscape : CoreWebView2PrintOrientation.Portrait;
        st.ColorMode = GrayMode.IsChecked == true ? CoreWebView2PrintColorMode.Grayscale : CoreWebView2PrintColorMode.Color;
        st.ScaleFactor = scale / 100.0;
        st.ShouldPrintBackgrounds = BackgroundCheck.IsChecked == true;
        st.ShouldPrintHeaderAndFooter = HeaderCheck.IsChecked == true;
        return st;
    }

    private void Opt_Changed(object s, RoutedEventArgs e) { if (_ready) { _rebuildTimer.Stop(); _rebuildTimer.Start(); } }
    private void Scale_Changed(object s, TextChangedEventArgs e) { if (_ready) { _rebuildTimer.Stop(); _rebuildTimer.Start(); } }

    // ───────── プレビュー ─────────

    /// <summary>いまの設定で印刷結果を PDF にして読み込み、ページを並べ直す</summary>
    private async Task BuildPreviewAsync()
    {
        int gen = ++_buildGen;
        var st = MakeSettings();
        if (st == null) { StatusLabel.Text = "倍率は 10〜200 の数字で入力してください。"; return; }
        StatusLabel.Text = "";
        PreviewMessage.Text = "プレビューを作成中...";
        PreviewMessage.Visibility = Visibility.Visible;
        try
        {
            using var src = await _core.PrintToPdfStreamAsync(st);
            var ms = new MemoryStream();
            await src.CopyToAsync(ms);
            ms.Position = 0;
            if (gen != _buildGen) return;
            var pdf = await PdfDocument.LoadFromStreamAsync(ms.AsRandomAccessStream());
            if (gen != _buildGen) return;
            _pdf = pdf;
            PageCountText.Text = pdf.PageCount > MaxPreviewPages
                ? $"全 {pdf.PageCount} ページ（先頭の {MaxPreviewPages} ページを表示）" : $"全 {pdf.PageCount} ページ";
            if (_fit) ApplyFit();
            await RenderPagesAsync();
        }
        catch (Exception ex)
        {
            if (gen != _buildGen) return;
            _pdf = null;
            PagePanel.Children.Clear();
            PageCountText.Text = "";
            PreviewMessage.Text = "プレビューを作成できませんでした。";
            PreviewMessage.Visibility = Visibility.Visible;
            StatusLabel.Text = ex.Message;
        }
    }

    /// <summary>1ページ目の幅がプレビューの幅に収まる倍率にする</summary>
    private void ApplyFit()
    {
        if (_pdf == null || _pdf.PageCount == 0) return;
        using var page = _pdf.GetPage(0);
        double pageW = page.Size.Width * 96.0 / 72.0;
        double avail = PreviewScroll.ActualWidth - 56;
        if (pageW > 0 && avail > 0) _zoom = Math.Clamp(avail / pageW, 0.2, 2.0);
    }

    /// <summary>読み込み済みの PDF を、いまの倍率で描き直す（ページごとに順に表示していく）</summary>
    private async Task RenderPagesAsync()
    {
        var pdf = _pdf;
        if (pdf == null) return;
        int rg = ++_renderGen;
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
        PagePanel.Children.Clear();
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        bool gray = GrayMode.IsChecked == true;
        uint count = Math.Min(pdf.PageCount, (uint)MaxPreviewPages);
        try
        {
            for (uint i = 0; i < count; i++)
            {
                if (rg != _renderGen) return;
                using var page = pdf.GetPage(i);
                double w = page.Size.Width * 96.0 / 72.0 * _zoom;
                double h = page.Size.Height * 96.0 / 72.0 * _zoom;
                var opt = new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, w * dpi),
                    DestinationHeight = (uint)Math.Max(1, h * dpi),
                };
                using var ras = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ras, opt);
                if (rg != _renderGen) return;
                ras.Seek(0);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ras.AsStream();
                bmp.EndInit();
                bmp.Freeze();
                BitmapSource shown = bmp;
                if (gray)
                {
                    var g = new FormatConvertedBitmap(bmp, PixelFormats.Gray8, null, 0);
                    g.Freeze();
                    shown = g;
                }
                var img = new Image { Source = shown, Width = w, Height = h, Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                var paper = new Border
                {
                    Background = Brushes.White,
                    Child = img,
                    Effect = ThemeManager.IsMetro ? null : new DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Opacity = 0.35 },
                };
                var label = new TextBlock
                {
                    Text = $"{i + 1} / {pdf.PageCount}",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 14),
                };
                PagePanel.Children.Add(paper);
                PagePanel.Children.Add(label);
                PreviewMessage.Visibility = Visibility.Collapsed;
            }
            if (count == 0) { PreviewMessage.Text = "印刷するページがありません。"; PreviewMessage.Visibility = Visibility.Visible; }
        }
        catch (Exception ex)
        {
            if (rg != _renderGen) return;
            StatusLabel.Text = ex.Message;
        }
    }

    private void SetZoom(double z)
    {
        _fit = false;
        _zoom = Math.Clamp(z, 0.2, 2.0);
        _ = RenderPagesAsync();
    }
    private void ZoomIn_Click(object s, RoutedEventArgs e) => SetZoom(_zoom + 0.15);
    private void ZoomOut_Click(object s, RoutedEventArgs e) => SetZoom(_zoom - 0.15);
    private void ZoomFit_Click(object s, RoutedEventArgs e) { _fit = true; ApplyFit(); _ = RenderPagesAsync(); }

    /// <summary>ウィンドウの大きさが変わったとき、「幅に合わせる」なら描き直す</summary>
    private void Preview_SizeChanged(object s, SizeChangedEventArgs e)
    {
        if (!_ready || !_fit || !e.WidthChanged) return;
        _refitTimer.Stop();
        _refitTimer.Start();
    }

    private void Print_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        if (PrinterBox.SelectedItem is not string printer)
        {
            RetroMessage.Show(this, "印刷できるプリンターが見つかりません。", "印刷");
            return;
        }
        if (!double.TryParse(ScaleBox.Text, out var scale) || scale < 10 || scale > 200)
        {
            RetroMessage.Show(this, "倍率は 10〜200 の数字で入力してください。", "印刷");
            ScaleBox.Focus();
            return;
        }
        if (!int.TryParse(CopiesBox.Text, out var copies) || copies < 1 || copies > 999)
        {
            RetroMessage.Show(this, "部数は 1〜999 の数字で入力してください。", "印刷");
            CopiesBox.Focus();
            return;
        }

        var st = MakeSettings()!;
        st.PrinterName = printer;
        st.Copies = copies;
        if (SomePages.IsChecked == true && !string.IsNullOrWhiteSpace(RangeBox.Text))
            st.PageRanges = RangeBox.Text.Trim();

        IsEnabled = false;
        try
        {
            var result = await _core.PrintAsync(st);
            if (result == CoreWebView2PrintStatus.Succeeded) { DialogResult = true; return; }
            RetroMessage.Show(this, result == CoreWebView2PrintStatus.PrinterUnavailable
                ? "プリンターを使用できません。" : "印刷に失敗しました。", "印刷");
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "印刷に失敗しました。\n" + ex.Message, "印刷");
        }
        IsEnabled = true;
    }, "PrintWindow.Print_Click");

    private void Pdf_Click(object s, RoutedEventArgs e) { WantPdf = true; DialogResult = false; }
    private void Cancel_Click(object s, RoutedEventArgs e) => Close();
}
