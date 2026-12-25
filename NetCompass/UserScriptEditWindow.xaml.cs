using System.Windows;

namespace NetCompass;

/// <summary>ユーザースクリプト1本の追加・編集（名前・適用するサイト・コード）</summary>
public partial class UserScriptEditWindow : Window
{
    private const string ScriptTemplate = @"// ==UserScript==
// @name         新しいスクリプト
// @description  説明
// @match        https://example.com/*
// @run-at       document-end
// ==/UserScript==

(function () {
    'use strict';

})();
";

    private readonly UserScriptEntry? _entry;
    private bool _touched;   // 適用先を自分で触ったか（新規で触っていなければ、@match / @include から決める）

    /// <summary>保存したスクリプトのファイル名（OK で閉じたあとに使う）</summary>
    public string? SavedFile { get; private set; }

    public UserScriptEditWindow(UserScriptEntry? entry)
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        _entry = entry;
        if (entry == null)
        {
            Title = "ユーザースクリプトの追加";
            AllRadio.IsChecked = true;
        }
        else
        {
            NameBox.Text = UserScripts.DisplayName(entry);
            CodeBox.Text = UserScripts.CodeOf(entry.File);
            (entry.AllSites ? AllRadio : SitesRadio).IsChecked = true;
            SitesBox.Text = entry.Sites;
        }
        _touched = entry != null;
        SitesBox.IsEnabled = SitesRadio.IsChecked == true;
        Loaded += (_, _) => (entry == null ? CodeBox : NameBox).Focus();
    }

    private void Template_Click(object s, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(CodeBox.Text) &&
            !RetroMessage.Show(this, "入力済みのコードを、テンプレートで置き換えますか？", "ユーザースクリプト", true)) return;
        CodeBox.Text = ScriptTemplate;
        CodeBox.Focus();
    }

    private void Scope_Changed(object s, RoutedEventArgs e)
    {
        _touched = true;
        SitesBox.IsEnabled = SitesRadio.IsChecked == true;
        if (SitesBox.IsEnabled) SitesBox.Focus();
    }

    private void Sites_Changed(object s, System.Windows.Controls.TextChangedEventArgs e) => _touched = true;

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CodeBox.Text))
        {
            RetroMessage.Show(this, "スクリプトのコードが空です。", "ユーザースクリプト");
            return;
        }
        var all = AllRadio.IsChecked == true;
        if (!all && string.IsNullOrWhiteSpace(SitesBox.Text))
        {
            RetroMessage.Show(this, "「特定のサイト」を選んだときは、適用するサイトを入力してください。", "ユーザースクリプト");
            SitesBox.Focus();
            return;
        }
        // ハッシュの無い @require は、取得先の内容がそのまま実行されるので、保存の前に知らせる（内容を変えていない保存では聞かない）
        if (_entry == null || CodeBox.Text != UserScripts.CodeOf(_entry.File))
        {
            var unchecked_ = UserScripts.ParseMeta(CodeBox.Text).Require
                .Where(u => !System.Text.RegularExpressions.Regex.IsMatch(u, "#(.*[,;])?sha(256|384|512)[=-]", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                .ToList();
            if (unchecked_.Count > 0 && !RetroMessage.Show(this,
                    "次の @require には、内容を確かめるハッシュ（#sha256=…）がありません。\n取得先の内容が、そのまま実行されます。\n\n"
                    + string.Join("\n", unchecked_.Take(5)) + (unchecked_.Count > 5 ? "\nほか " + (unchecked_.Count - 5) + " 件" : "")
                    + "\n\n信頼できる取得先ですか？ このまま保存しますか？", "ユーザースクリプト", confirm: true, defaultNo: true))
                return;
        }
        try
        {
            SavedFile = UserScripts.Save(_entry, CodeBox.Text, NameBox.Text, all, SitesBox.Text, _entry == null && !_touched).File;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Program.LogIgnored("UserScriptEditWindow.Ok_Click", ex);
            RetroMessage.Show(this, "保存できませんでした。\n" + ex.Message, "ユーザースクリプト");
        }
    }
}
