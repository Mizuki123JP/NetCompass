using System.Windows;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── URLをQRコードで表示 ─────────

    private void ShowQrFor(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u)
            || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
        {
            StatusText.Text = "このアドレスはQRコードにできません";
            return;
        }
        new QrWindow(url) { Owner = this }.Show();
    }

    private void ShowQr_Click(object s, RoutedEventArgs e)
    {
        if (_current != null) ShowQrFor(TabAddress(_current));
    }
}
