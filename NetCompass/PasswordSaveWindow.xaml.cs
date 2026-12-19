using System.Windows;

namespace NetCompass;

public enum PasswordSaveChoice { Later, Save, Never }

/// <summary>ログインしたときの「パスワードを保存しますか？」の確認画面（Edge 標準の確認の代わり）</summary>
public partial class PasswordSaveWindow : Window
{
    public PasswordSaveChoice Choice { get; private set; } = PasswordSaveChoice.Later;
    public string UserName => UserBox.Text.Trim();
    public string Password => ShowChk.IsChecked == true ? PassPlain.Text : PassBox.Password;

    public PasswordSaveWindow(string origin, string user, string pass, bool update)
    {
        InitializeComponent();
        SiteText.Text = origin;
        UserBox.Text = user;
        PassBox.Password = pass;
        if (update)
        {
            Title = "パスワードの更新";
            MessageText.Text = "保存してあるパスワードと違います。新しいパスワードに更新しますか？";
            SaveBtn.Content = "更新(_U)";
        }
        else MessageText.Text = "このサイトのユーザー名とパスワードを保存しますか？";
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

    private void Save_Click(object s, RoutedEventArgs e) { if (Password.Length == 0) return; Choice = PasswordSaveChoice.Save; DialogResult = true; }
    private void Later_Click(object s, RoutedEventArgs e) { Choice = PasswordSaveChoice.Later; DialogResult = false; }
    private void Never_Click(object s, RoutedEventArgs e) { Choice = PasswordSaveChoice.Never; DialogResult = false; }
}
