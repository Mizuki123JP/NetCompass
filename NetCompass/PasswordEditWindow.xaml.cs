using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace NetCompass;

/// <summary>パスワードマネージャーでの、追加・編集の入力画面</summary>
public partial class PasswordEditWindow : Window
{
    public string Origin { get; private set; } = "";
    public string UserName => UserBox.Text.Trim();
    public string Password => ShowChk.IsChecked == true ? PassPlain.Text : PassBox.Password;

    public PasswordEditWindow(string origin, string user, string pass, bool isNew)
    {
        InitializeComponent();
        if (!isNew) Title = "パスワードの編集";
        SiteBox.Text = origin;
        UserBox.Text = user;
        PassBox.Password = pass;
        Loaded += (_, _) => (isNew ? SiteBox : PassBox as UIElement).Focus();
    }

    private void ShowChk_Changed(object s, RoutedEventArgs e)
    {
        if (ShowChk.IsChecked == true)
        {
            PassPlain.Text = PassBox.Password;
            PassBox.Visibility = Visibility.Collapsed;
            PassPlain.Visibility = Visibility.Visible;
        }
        else
        {
            PassBox.Password = PassPlain.Text;
            PassPlain.Text = "";
            PassPlain.Visibility = Visibility.Collapsed;
            PassBox.Visibility = Visibility.Visible;
        }
    }

    private void Generate_Click(object s, RoutedEventArgs e)
    {
        // 紛らわしい文字（0/O・1/l/I）は避けた、20文字のランダムなパスワード
        const string chars = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789!@#$%^&*-_+=";
        var sb = new StringBuilder();
        for (int i = 0; i < 20; i++) sb.Append(chars[RandomNumberGenerator.GetInt32(chars.Length)]);
        ShowChk.IsChecked = true;   // 作ったものが見えるようにする
        PassPlain.Text = sb.ToString();
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var origin = PasswordStore.NormalizeOrigin(SiteBox.Text);
        if (origin == null)
        {
            RetroMessage.Show(this, "サイトのURLを入力してください（http または https のサイトのみ）。", "パスワードマネージャー");
            SiteBox.Focus();
            return;
        }
        if (Password.Length == 0 || Password.Length > 512 || UserName.Length > 256)
        {
            RetroMessage.Show(this, "パスワードを入力してください（512 文字まで）。ユーザー名は 256 文字までです。", "パスワードマネージャー");
            return;
        }
        Origin = origin;
        DialogResult = true;
    }
}
