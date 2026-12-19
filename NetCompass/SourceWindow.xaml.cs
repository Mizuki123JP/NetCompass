using System.Windows;

namespace NetCompass;

public partial class SourceWindow : Window
{
    public SourceWindow(string url, string html)
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        var display = UrlHelper.ToDisplay(url);
        Title = "ページのソース - " + display;
        InfoText.Text = "表示中のページのHTML（現在のDOM）: " + display;
        Box.Text = html;
    }
}
