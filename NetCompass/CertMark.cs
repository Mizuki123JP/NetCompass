using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace NetCompass;

/// <summary>証明書エラーを無視して開いたアドレスの「https://」を、赤い取り消し線つきで表示する</summary>
internal static class CertMark
{
    public static Run Scheme(string text) => new(text)
    {
        Foreground = new SolidColorBrush(ThemeManager.Current == "Dark" ? Color.FromRgb(0xFF, 0x70, 0x70) : Color.FromRgb(0xC0, 0x00, 0x00)),
        TextDecorations = TextDecorations.Strikethrough,
    };

    /// <summary>ポップアップやアプリの窓の、アドレスを出す欄に入れる</summary>
    public static void Show(TextBlock target, string url, bool bypassed)
    {
        var shown = UrlHelper.ToDisplay(url);
        if (!bypassed || !shown.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { target.Text = shown; return; }
        target.Inlines.Clear();
        target.Inlines.Add(Scheme(shown[..8]));
        target.Inlines.Add(new Run(shown[8..]));
    }
}
