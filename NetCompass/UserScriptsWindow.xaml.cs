using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>環境設定 →「ユーザースクリプト」。スクリプトの追加・編集・削除・ON/OFF の切り替えをする（変更はその場で保存される）</summary>
public partial class UserScriptsWindow : Window
{
    public class Row
    {
        public string File { get; set; } = "";
        public string Title { get; set; } = "";
        public string Summary { get; set; } = "";
        public bool IsOn { get; set; }
    }

    public UserScriptsWindow()
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        // Enter で編集、Delete で削除
        ScriptList.PreviewKeyDown += (s, e) =>
        {
            if (e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase) return;
            if (e.Key == System.Windows.Input.Key.Enter) { Edit_Click(s, e); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Delete) { Delete_Click(s, e); e.Handled = true; }
        };
        UserScripts.Rescan();
        Refresh(null);
    }

    private Row? Sel => ScriptList.SelectedItem as Row;

    private void Refresh(string? select)
    {
        var rows = UserScripts.All().Select(e =>
        {
            var m = UserScripts.MetaOf(e.File);
            var scope = e.AllSites ? "すべてのサイト"
                : "特定のサイト: " + string.Join("、", UserScripts.SplitSites(e.Sites));
            var ver = string.IsNullOrEmpty(m.Version) ? "" : "v" + m.Version + " ・ ";
            return new Row { File = e.File, Title = UserScripts.DisplayName(e), IsOn = e.Enabled, Summary = $"{ver}{scope} ・ {e.File}" };
        }).ToList();
        ScriptList.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (select != null) ScriptList.SelectedItem = rows.FirstOrDefault(r => r.File == select);
    }

    private void Edit(string? file)
    {
        var entry = file == null ? null : UserScripts.All().FirstOrDefault(x => x.File == file);
        if (file != null && entry == null) return;
        var win = new UserScriptEditWindow(entry) { Owner = this };
        if (win.ShowDialog() == true) Refresh(win.SavedFile);
    }

    private void New_Click(object s, RoutedEventArgs e) => Edit(null);
    private void Edit_Click(object s, RoutedEventArgs e) { if (Sel is { } r) Edit(r.File); }
    private void List_DoubleClick(object s, System.Windows.Input.MouseButtonEventArgs e) { if (Sel is { } r) Edit(r.File); }

    private void Import_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "ユーザースクリプトを選ぶ",
            Filter = "ユーザースクリプト (*.user.js;*.js)|*.user.js;*.js|すべてのファイル (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dlg.FileName).Length > 2_000_000) { RetroMessage.Show(this, "ファイルが大きすぎます（2MBまで）。", "ユーザースクリプト"); return; }
            var entry = UserScripts.Save(null, File.ReadAllText(dlg.FileName), null, true, "", true);
            Refresh(entry.File);
        }
        catch (Exception ex)
        {
            Program.LogIgnored("UserScriptsWindow.Import_Click", ex);
            RetroMessage.Show(this, "追加できませんでした。\n" + ex.Message, "ユーザースクリプト");
        }
    }

    private void Delete_Click(object s, RoutedEventArgs e)
    {
        if (Sel is not { } r) return;
        if (!RetroMessage.Show(this, $"「{r.Title}」を削除しますか？\n（scripts フォルダーのファイルも削除されます）", "ユーザースクリプト", true)) return;
        if (!UserScripts.Delete(r.File))
            RetroMessage.Show(this, "ファイルを削除できませんでした（ほかのプログラムが使っている可能性があります）。\nスクリプトは無効にしました。しばらくしてからもう一度削除してください。", "ユーザースクリプト");
        Refresh(null);
    }

    private void Enabled_Click(object s, RoutedEventArgs e)
    {
        if (s is CheckBox cb && cb.DataContext is Row r) UserScripts.SetEnabled(r.File, cb.IsChecked == true);
    }

    private void OpenFolder_Click(object s, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(UserScripts.Dir);
            Process.Start("explorer.exe", $"\"{UserScripts.Dir}\"");
        }
        catch (Exception ex) { Program.LogIgnored("UserScriptsWindow.OpenFolder_Click", ex); }
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
