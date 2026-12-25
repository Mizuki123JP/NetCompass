using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>Google（Apps Script）翻訳の設定ガイド</summary>
internal static class GasSetupWindow
{
    public static void Show(Window owner, Action saved)
    {
        // 前に保存した合言葉があれば使い回す（デプロイし直さなくて済むように）
        var current = App.Settings.Data.TranslatorEngine;
        App.Settings.Data.TranslatorEngine = "gas";
        var old = (TranslatorSecret.Load() ?? "").Split('#', 2);
        App.Settings.Data.TranslatorEngine = current;
        var token = old.Length == 2 ? old[1] : Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        var panel = new StackPanel { Margin = new Thickness(16) };
        var win = new Window
        {
            Style = (Style)Application.Current.FindResource("NcWindow"),
            Title = "Google翻訳（Apps Script）の設定",
            Width = 500,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontSize = 12,
            Content = panel,
        };
        void Text(string s) => panel.Children.Add(new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) });
        Button Add(string label, Action click)
        {
            var b = new Button { Content = label, Style = (Style)win.FindResource("DialogButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0) };
            b.Click += (_, _) =>
            {
                try { click(); }
                catch (Exception ex) { Program.LogIgnored("GasSetupWindow", ex); RetroMessage.Show(win, "操作できませんでした。もう一度お試しください。", "翻訳"); }
            };
            panel.Children.Add(b);
            return b;
        }

        Text("1. スクリプトをコピーします（合言葉は自動で入ります）。");
        Add("スクリプトをコピー", () =>
        {
            using var stream = typeof(GasSetupWindow).Assembly.GetManifestResourceStream("GasTranslate.gs")!;
            using var reader = new StreamReader(stream);
            // コピーした時点で合言葉を保存する（画面を開き直しても、同じ合言葉を使う）
            var engine = App.Settings.Data.TranslatorEngine;
            App.Settings.Data.TranslatorEngine = "gas";
            var stored = (TranslatorSecret.Load() ?? "").Split('#', 2);
            if (stored.Length != 2) TranslatorSecret.Save("#" + token);
            App.Settings.Data.TranslatorEngine = engine;
            Clipboard.SetText(reader.ReadToEnd().Replace("const TOKEN = 'CHANGE_ME';", $"const TOKEN = '{token}';"));
        });
        Text("2. Apps Script を開き、「新しいプロジェクト」を作って、中身を全部消してから貼り付け、保存します。");
        Add("Apps Script を開く", () => Process.Start(new ProcessStartInfo("https://script.google.com/home") { UseShellExecute = true }));
        Text("3. 「デプロイ」→「新しいデプロイ」→ 種類は「ウェブアプリ」。\n「次のユーザーとして実行」は「自分」、「アクセスできるユーザー」は「全員」にして、デプロイし、権限を承認します。");
        Text("4. 表示された「/exec」で終わるURLを、下に貼り付けます。URLと合言葉は他人に教えないでください。");
        var url = new TextBox { Text = old.Length == 2 ? old[0] : "", Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(3) };
        panel.Children.Add(url);

        Button test = null!;
        test = Add("保存して接続テスト", () => AsyncHandler.Run(async () =>
        {
            var address = url.Text.Trim();
            if (!address.StartsWith("https://script.google.com/", StringComparison.Ordinal) || !address.EndsWith("/exec", StringComparison.Ordinal))
            { RetroMessage.Show(win, "「/exec」で終わるウェブアプリのURLを貼り付けてください。", "翻訳"); return; }

            var before = App.Settings.Data.TranslatorEngine;
            App.Settings.Data.TranslatorEngine = "gas";   // キーの保存先は、選んでいるサービスで決まる
            test.IsEnabled = false;
            var ok = false;
            try
            {
                if (!TranslatorSecret.Save(address + "#" + token)) { RetroMessage.Show(win, "保存できませんでした。", "翻訳"); return; }
                await new GasTranslator().TranslateAsync(new[] { "Hello" }, null, "ja", CancellationToken.None);
                ok = true;
                App.Settings.Save();
                TranslationService.ClearCache();
                saved();
                RetroMessage.Show(win, "接続できました。翻訳サービスを Google に切り替えました。", "翻訳");
                win.Close();
            }
            catch (TranslateException ex)
            {
                var hint = ex.Kind == TranslateError.Unauthorized
                    ? "\n\nスクリプトを貼り直して保存したあと、「デプロイを管理」→鉛筆のアイコン→バージョン「新バージョン」→「デプロイ」で反映してください。" : "";
                RetroMessage.Show(win, ex.Message + hint, "翻訳");
            }
            finally
            {
                if (!ok) App.Settings.Data.TranslatorEngine = before;
                test.IsEnabled = true;
            }
        }, "GasSetupWindow.Test"));

        SubWindow.Open(win);
    }
}
