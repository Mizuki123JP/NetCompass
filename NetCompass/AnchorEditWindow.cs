using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>アンカーの名前と一言メモを書き換える小さな画面（OK を押すと、アンカーに反映する。保存は呼び出し側）</summary>
internal sealed class AnchorEditWindow : Window
{
    public AnchorEditWindow(Anchor a)
    {
        Title = "アンカーの名前とメモ";
        Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "NcWindow");
        SetResourceReference(BackgroundProperty, "C_EEF2F8");

        var auto = a.AutoName.Length > 40 ? a.AutoName[..40] + "…" : a.AutoName;
        var nameBox = new TextBox { Text = a.Name, MaxLength = 80, Margin = new Thickness(0, 3, 0, 2) };
        var noteBox = new TextBox { Text = a.Note, MaxLength = 200, Margin = new Thickness(0, 3, 0, 0) };

        var body = new StackPanel { Margin = new Thickness(18, 16, 18, 14) };
        body.Children.Add(new TextBlock { Text = "名前" });
        body.Children.Add(nameBox);
        body.Children.Add(new TextBlock { Text = "空にすると、自動の名前（" + auto + "）に戻ります", Foreground = System.Windows.Media.Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "一言メモ（一覧とメニューのヒントに出ます）" });
        body.Children.Add(noteBox);

        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(14, 2, 14, 2), Margin = new Thickness(4, 0, 0, 0) };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, Padding = new Thickness(14, 2, 14, 2), Margin = new Thickness(4, 0, 0, 0) };
        ok.SetResourceReference(StyleProperty, "DialogButton");
        cancel.SetResourceReference(StyleProperty, "DialogButton");
        ok.Click += (_, _) =>
        {
            var typed = nameBox.Text.Trim();
            // 自動の名前のままなら「自動」として保存する（あとで見出しが変わっても追従できるように）
            a.CustomName = typed == a.AutoName ? "" : typed;
            a.Note = noteBox.Text.Trim();
            DialogResult = true;
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 4, 8, 8) };
        bar.Children.Add(ok);
        bar.Children.Add(cancel);

        var panel = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        panel.Children.Add(bar);
        panel.Children.Add(body);
        Content = panel;
        Loaded += (_, _) => { nameBox.Focus(); nameBox.SelectAll(); };
    }
}
