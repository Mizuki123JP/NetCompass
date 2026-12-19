using System.Windows;
using System.Windows.Media;

namespace NetCompass;

/// <summary>選択した文章の原文と翻訳結果を見せる画面。状態（翻訳中・成功・失敗）は上の帯に出す</summary>
public partial class TranslateWindow : Window
{
    private readonly string _text;
    private readonly bool _stealth;
    private readonly string? _url;
    private readonly bool _truncated;
    private CancellationTokenSource? _cts;

    public TranslateWindow(string text, bool stealth, string? url, bool truncated)
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        _text = text; _stealth = stealth; _url = url; _truncated = truncated;
        SourceBox.Text = text;
        UpdateTargetLabel();
        Loaded += (_, _) => _ = RunAsync();
        Closed += (_, _) => _cts?.Cancel();   // 閉じたら、待っている翻訳もやめる
    }

    private void UpdateTargetLabel() =>
        TargetLabel.Text = "翻訳（" + TranslationLanguages.NameOf(App.Settings.Data.TranslateTarget) + "）";

    private void SetStatus(string msg, bool error)
    {
        StatusText.Text = msg;
        if (error) StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xD0, 0x45, 0x45));
        else StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "C_4B5A75");
    }

    private async Task RunAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        ResultBox.Text = "";
        CopyButton.IsEnabled = false;
        RetryButton.Visibility = SettingsButton.Visibility = Visibility.Collapsed;
        SetStatus("翻訳しています...", false);
        try
        {
            var r = await TranslationService.TranslateAsync(_text, _stealth, _url, cts.Token);
            if (cts.IsCancellationRequested) return;
            ResultBox.Text = r.Text;
            CopyButton.IsEnabled = r.Text.Length > 0;
            var msg = "翻訳しました";
            if (!string.IsNullOrEmpty(r.DetectedLanguage)) msg += "（原文の言語: " + TranslationLanguages.NameOf(r.DetectedLanguage) + "）";
            if (r.FromCache) msg += " ・前回の結果を表示しています";
            if (_truncated || r.Truncated) msg += " ・長いため、先頭の " + TranslationService.MaxSelectionChars + " 文字だけ翻訳しました";
            SetStatus(msg, false);
        }
        catch (OperationCanceledException) { }
        catch (TranslateException ex)
        {
            if (cts.IsCancellationRequested) return;
            SetStatus(ex.Message, true);
            bool config = ex.Kind is TranslateError.NotConfigured or TranslateError.Unauthorized or TranslateError.Forbidden or TranslateError.BadRequest;
            SettingsButton.Visibility = config ? Visibility.Visible : Visibility.Collapsed;
            RetryButton.Visibility = ex.Kind is TranslateError.Blocked or TranslateError.NotConfigured ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            Program.LogIgnored("TranslateWindow.RunAsync", ex);   // 翻訳した文章は記録しない
            if (cts.IsCancellationRequested) return;
            SetStatus("翻訳中に問題が起きました。もう一度お試しください。", true);
            RetryButton.Visibility = Visibility.Visible;
        }
    }

    private void Retry_Click(object s, RoutedEventArgs e) => _ = RunAsync();

    private void Settings_Click(object s, RoutedEventArgs e)
    {
        MainWindow.OpenSettingsForTranslate();
        UpdateTargetLabel();
        _ = RunAsync();   // 設定を直したあとに、そのままやり直す
    }

    private void Copy_Click(object s, RoutedEventArgs e)
    {
        try { Clipboard.SetText(ResultBox.Text); SetStatus("翻訳結果をコピーしました", false); }
        catch (Exception ex) { Program.LogIgnored("TranslateWindow.Copy_Click", ex); }
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
