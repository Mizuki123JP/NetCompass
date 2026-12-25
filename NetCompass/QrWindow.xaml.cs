using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NetCompass;

/// <summary>URLをQRコードにして見せる画面。作るのも表示も、このパソコンの中だけで行う（通信はしない）</summary>
public partial class QrWindow : Window
{
    private readonly string _raw;
    private BitmapSource? _bitmap;

    public QrWindow(string url)
    {
        InitializeComponent();
        _raw = url;
        Loaded += (_, _) => Rebuild();
    }

    private void Clean_Changed(object s, RoutedEventArgs e) { if (IsLoaded) Rebuild(); }

    private void Rebuild()
    {
        string url = _raw;
        int removed = 0;
        if (CleanCheck.IsChecked == true) (url, removed) = UrlCleaner.Clean(_raw);
        UrlBox.Text = url;
        MessageText.Text = removed > 0 ? "追跡用の情報を " + removed + " 個除きました" : "";

        _bitmap = null;
        QrImage.Source = null;
        try { _bitmap = MakeQr(url); QrImage.Source = _bitmap; }
        catch (Exception ex)
        {
            Program.LogIgnored("QrWindow.Rebuild", ex);   // URLそのものは記録しない
            MessageText.Text = "アドレスが長すぎるなどの理由で、QRコードにできませんでした";
        }
        CopyButton.IsEnabled = SaveButton.IsEnabled = _bitmap != null;
    }

    /// <summary>QRコードの白黒の画像を作る（誤り訂正はM。まわりの余白は4マス）</summary>
    private static BitmapSource MakeQr(string text)
    {
        using var gen = new QRCoder.QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCoder.QRCodeGenerator.ECCLevel.M);
        var m = data.ModuleMatrix;
        int n = m.Count;
        const int border = 4;
        int scale = Math.Max(3, 440 / (n + border * 2));
        int size = (n + border * 2) * scale;
        var px = new byte[size * size];
        Array.Fill(px, (byte)255);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                if (!m[y][x]) continue;
                for (int dy = 0; dy < scale; dy++)
                {
                    int row = ((y + border) * scale + dy) * size + (x + border) * scale;
                    for (int dx = 0; dx < scale; dx++) px[row + dx] = 0;
                }
            }
        var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, px, size);
        bmp.Freeze();
        return bmp;
    }

    private void Copy_Click(object s, RoutedEventArgs e)
    {
        if (_bitmap == null) return;
        try { Clipboard.SetImage(_bitmap); MessageText.Text = "QRコードの画像をコピーしました"; }
        catch (Exception ex) { Program.LogIgnored("QrWindow.Copy_Click", ex); MessageText.Text = "コピーできませんでした"; }
    }

    private void Save_Click(object s, RoutedEventArgs e)
    {
        if (_bitmap == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "PNG 画像 (*.png)|*.png", FileName = "qrcode.png", DefaultExt = ".png" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(_bitmap));
            using var ms = new System.IO.MemoryStream();
            enc.Save(ms);
            JsonFile.WriteAtomic(dlg.FileName, ms.ToArray());   // 失敗しても、元の画像は残る
            MessageText.Text = "保存しました";
        }
        catch (Exception ex) { Program.LogIgnored("QrWindow.Save_Click", ex); RetroMessage.Show(this, "画像を保存できませんでした。\n" + ex.Message, Title); }
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
