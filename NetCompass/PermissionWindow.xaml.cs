using System.Windows;

namespace NetCompass;

/// <summary>サイトからのカメラ・マイク・位置情報などの要求に答える画面</summary>
public partial class PermissionWindow : Window
{
    public bool Allowed { get; private set; }
    public bool Answered { get; private set; }
    public bool Remember => RememberChk.IsChecked == true;

    public PermissionWindow(string origin, string what, bool stealth = false)
    {
        InitializeComponent();
        // Stealth では、答えを残さない。Stealth のウィンドウをすべて閉じるまでだけ覚える
        if (stealth) RememberChk.Content = "Stealth を閉じるまで、この選択を記憶する";
        SiteText.Text = origin;
        MessageText.Text = $"このサイトが「{what}」の使用を求めています。許可しますか？";
    }

    private void Allow_Click(object s, RoutedEventArgs e) { Allowed = true; Answered = true; DialogResult = true; }
    private void Block_Click(object s, RoutedEventArgs e) { Allowed = false; Answered = true; DialogResult = false; }
}
