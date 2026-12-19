using System.Windows;

namespace NetCompass;

/// <summary>フォルダーの名前を入力する小さな画面（新規作成・名前の変更）</summary>
public partial class FolderNameWindow : Window
{
    public string FolderName { get; private set; } = "";

    public FolderNameWindow(string caption, string initial = "")
    {
        InitializeComponent();
        Title = caption;
        NameBox.Text = initial;
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var name = FavPath.CleanName(NameBox.Text);
        if (name.Length == 0) { NameBox.Focus(); return; }
        FolderName = name;
        DialogResult = true;
    }
}
