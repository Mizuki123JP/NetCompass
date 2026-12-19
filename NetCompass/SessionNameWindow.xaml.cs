using System.Windows;

namespace NetCompass;

/// <summary>セッションのバックアップに付ける名前を入力する小さな画面（新しく保存・名前の変更）</summary>
public partial class SessionNameWindow : Window
{
    public string BackupName { get; private set; } = "";

    public SessionNameWindow(string title, string name)
    {
        InitializeComponent();
        Title = title;
        NameBox.Text = name;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var name = SessionBackup.NormalizeName(NameBox.Text);
        if (name.Length == 0) { RetroMessage.Show(this, "名前を入力してください。", Title); return; }
        BackupName = name;
        DialogResult = true;
    }
}
