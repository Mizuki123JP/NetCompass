using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>
/// データのインポートで、復元する項目を選ぶ画面。
/// ShowDialog() が true で戻ったとき、SelectedKeys に選んだ項目、RestartNow に「今すぐ再起動するか」が入る
/// </summary>
public sealed class DataImportWindow : Window
{
    private readonly List<(BackupCategory Cat, CheckBox Box)> _boxes = new();

    public List<string> SelectedKeys => _boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Cat.Key).ToList();
    public bool RestartNow { get; private set; }
    private readonly List<string> _risky;

    public DataImportWindow(BackupPreview preview)
    {
        var app = Application.Current;
        _risky = DataBackup.DescribeSettings(preview);
        Style = (Style)app.FindResource("NcWindow");
        Title = "データのインポート";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontSize = 12;
        SetResourceReference(BackgroundProperty, "C_EEF2F8");
        SetResourceReference(FontFamilyProperty, "MainFont");   // テーマに追従させる

        var buttonStyle = (Style)app.FindResource("DialogButton");
        var body = new StackPanel { Margin = new Thickness(20, 16, 20, 14) };

        var when = preview.Created != null ? preview.Created.Value.ToString("yyyy/M/d HH:mm") : "不明";
        var ver = preview.AppVersion.Length > 0 ? $"（NetCompass {preview.AppVersion}）" : "";
        body.Children.Add(new TextBlock
        {
            Text = $"バックアップの作成日時: {when}{ver}",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });
        body.Children.Add(new TextBlock
        {
            Text = "復元する項目を選んでください。選んだ項目は、いまのデータが置き換わります。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });

        foreach (var cat in preview.Available)
        {
            var box = new CheckBox { Content = Label(preview, cat), IsChecked = !cat.HasScripts && !(cat.Key == "settings" && _risky.Count > 0), Margin = new Thickness(0, 3, 0, 3) };
            _boxes.Add((cat, box));
            body.Children.Add(box);
            if (cat.HasScripts) AddScriptNotice(body, preview);
            if (cat.Key == "settings" && _risky.Count > 0)
                body.Children.Add(new TextBlock
                {
                    Text = "注意: 通信先などを変える項目があります。自分で作ったバックアップのときだけ選んでください。\n" + string.Join("\n", _risky),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11,
                    Margin = new Thickness(20, 0, 0, 4),
                });
        }

        if (preview.Warnings.Count > 0)
            body.Children.Add(new TextBlock
            {
                Text = string.Join("\n", preview.Warnings.Select(w => "・" + w)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            });

        var note = new TextBlock
        {
            Text = "反映するには NetCompass を再起動します（開いているタブは、いったん閉じます。「前回のタブを復元する」の設定に従って開き直します）。"
                   + "反映する前の状態は、自動でバックアップに残します。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(0, 10, 0, 0),
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "C_6B7A94");
        body.Children.Add(note);

        var restart = new Button { Content = "復元して再起動(_R)", Style = buttonStyle, IsDefault = true };
        restart.Click += (_, _) => Finish(true);
        var later = new Button { Content = "次回の起動時に反映(_L)", Style = buttonStyle };
        later.Click += (_, _) => Finish(false);
        var cancel = new Button { Content = "キャンセル", Style = buttonStyle, IsCancel = true };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 4, 8, 4) };
        buttons.Children.Add(restart);
        buttons.Children.Add(later);
        buttons.Children.Add(cancel);
        var bar = new Border { Style = (Style)app.FindResource("Band"), BorderThickness = new Thickness(0, 1, 0, 0), Child = buttons };

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;
    }

    /// <summary>ユーザースクリプトの注意書きと、入っているスクリプトの名前・適用先の一覧</summary>
    private static void AddScriptNotice(StackPanel body, BackupPreview preview)
    {
        body.Children.Add(new TextBlock
        {
            Text = "注意: ユーザースクリプトは、ページの内容や入力したパスワードを読めます。自分で作ったバックアップのときだけ選んでください。"
                   + "復元したスクリプトはすべてオフになります。中身を確かめてからオンにしてください。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11,
            Margin = new Thickness(20, 0, 0, 4),
        });
        var list = DataBackup.DescribeScripts(preview);
        if (list.Count == 0) return;
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 90,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(20, 0, 0, 4),
            Content = new TextBlock { Text = string.Join("\n", list), TextWrapping = TextWrapping.Wrap, FontSize = 11 },
        });
    }

    private void Finish(bool restart)
    {
        if (SelectedKeys.Count == 0)
        {
            RetroMessage.Show(this, "復元する項目を1つ以上選んでください。", "データのインポート");
            return;
        }
        if (SelectedKeys.Contains("settings") && _risky.Count > 0
            && !RetroMessage.Show(this, "次の内容を含む「設定」を復元します。心当たりがありますか？\n\n" + string.Join("\n", _risky), "データのインポート", true, defaultNo: true)) return;
        RestartNow = restart;
        DialogResult = true;
    }

    /// <summary>項目名に、中身の数（ユーザースクリプトの個数など）を添える</summary>
    private static string Label(BackupPreview p, BackupCategory cat)
    {
        if (!cat.HasScripts) return cat.Label;
        int n = p.Files.Keys.Count(k => k.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase));
        return n > 0 ? $"{cat.Label}（{n} 個）" : cat.Label;
    }
}
