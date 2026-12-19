using System.Windows;
using System.Windows.Media;

namespace NetCompass;

/// <summary>サイトをアプリ（PWA）としてインストールする前の確認画面（名前とショートカットの作成先を選ぶ）</summary>
public partial class WebAppInstallWindow : Window
{
    public string AppName { get; private set; } = "";
    public bool AddStartMenu => StartMenuCheck.IsChecked == true;
    public bool AddDesktop => DesktopCheck.IsChecked == true;

    public WebAppInstallWindow(string name, string url, ImageSource? icon, bool update)
    {
        InitializeComponent();
        NameBox.Text = name;
        UrlText.Text = UrlHelper.ToDisplay(url);
        UrlText.ToolTip = url;
        IconImg.Source = icon ?? App.AppIcon;
        if (update)
        {
            Title = "アプリを更新";
            NoteText.Text = "このサイトはインストール済みです。名前・アイコン・ショートカットを、いまの内容で更新します。";
        }
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var name = WebAppInstaller.CleanName(NameBox.Text);
        if (name.Length == 0) { NameBox.Focus(); return; }
        AppName = name;
        DialogResult = true;
    }
}
