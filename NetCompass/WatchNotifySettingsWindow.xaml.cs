using System.Net.Mail;
using System.Windows;

namespace NetCompass;

/// <summary>ウォッチの通知先（画面の通知・メール・Webhook）の設定。メールのパスワードと Webhook の URL は、暗号化して別ファイルに保存する</summary>
public partial class WatchNotifySettingsWindow : Window
{
    private static readonly (string Label, string Value)[] HookKinds = { ("Discord", "Discord"), ("Slack", "Slack") };

    private readonly WatchNotifySecrets _saved;

    public WatchNotifySettingsWindow()
    {
        InitializeComponent();
        Scroll.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height * 0.88 - 100, 260, 820);
        var d = App.Settings.Data;
        WatchNotifySecret.BindLegacy(d);
        _saved = WatchNotifySecret.Load();

        ToastCheck.IsChecked = d.WatchToastEnabled;
        EmailCheck.IsChecked = d.WatchEmailEnabled;
        HostBox.Text = d.WatchEmailHost;
        PortBox.Text = d.WatchEmailPort.ToString();
        SslCheck.IsChecked = d.WatchEmailSsl;
        UserBox.Text = d.WatchEmailUser;
        FromBox.Text = d.WatchEmailFrom;
        ToBox.Text = d.WatchEmailTo;
        PassState.Text = _saved.SmtpPassword.Length == 0 ? "未設定"
            : _saved.SmtpTarget == WatchNotifySecret.TargetOf(d.WatchEmailHost, d.WatchEmailPort, d.WatchEmailSsl, d.WatchEmailUser)
                ? "保存済み（変えるときだけ入力）" : "送信先が変わっています。サーバー名を確かめて入力し直してください";
        PassDeleteCheck.IsEnabled = _saved.SmtpPassword.Length > 0;

        HookCheck.IsChecked = d.WatchWebhookEnabled;
        foreach (var k in HookKinds) HookKindBox.Items.Add(k.Label);
        HookKindBox.SelectedIndex = Math.Max(0, Array.FindIndex(HookKinds, k => k.Value == d.WatchWebhookKind));
        HookState.Text = _saved.WebhookUrl.Length > 0 ? "保存済み（変えるときだけ入力）" : "未設定";
        HookDeleteCheck.IsEnabled = _saved.WebhookUrl.Length > 0;
        IncludeTextCheck.IsChecked = d.WatchNotifyIncludeText;
        ScreenshotCheck.IsChecked = d.WatchNotifyScreenshot;
    }

    private string HookKind => HookKinds[Math.Max(0, HookKindBox.SelectedIndex)].Value;

    /// <summary>入力欄の送信先（ポートが数字でなければ 0）</summary>
    private string InputTarget()
        => WatchNotifySecret.TargetOf(HostBox.Text, int.TryParse(PortBox.Text.Trim(), out var p) ? p : 0, SslCheck.IsChecked == true, UserBox.Text);

    /// <summary>入力欄の値で、使うパスワード（入力があればそれ、削除にチェックがあれば空、無ければ保存済み。保存済みは送信先が同じときだけ）</summary>
    private string EffectivePassword()
        => PassDeleteCheck.IsChecked == true ? "" : PassBox.Password.Length > 0 ? PassBox.Password
            : _saved.SmtpTarget == InputTarget() ? _saved.SmtpPassword : "";

    private string EffectiveHookUrl()
        => HookDeleteCheck.IsChecked == true ? "" : HookUrlBox.Password.Trim().Length > 0 ? HookUrlBox.Password.Trim() : _saved.WebhookUrl;

    /// <summary>メールの入力を確かめて、送信設定にする。足りない・正しくないときは null（error に理由）</summary>
    private WatchEmailConfig? ReadEmail(out string error)
    {
        error = "";
        var host = HostBox.Text.Trim();
        if (host.Length == 0) { error = "SMTP サーバーを入力してください。"; return null; }
        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is < 1 or > 65535) { error = "ポートは 1〜65535 の数字で入力してください。"; return null; }
        var from = FromBox.Text.Trim();
        try { _ = new MailAddress(from); } catch (Exception) { error = "差出人のメールアドレスの形式が正しくありません。"; return null; }
        var to = ToBox.Text.Trim();
        var addrs = WatchNotifier.SplitAddresses(to).ToList();
        if (addrs.Count == 0) { error = "宛先を入力してください。"; return null; }
        foreach (var a in addrs)
            try { _ = new MailAddress(a); } catch (Exception) { error = $"宛先のメールアドレスの形式が正しくありません: {a}"; return null; }
        if (UserBox.Text.Trim().Length > 0 && _saved.SmtpPassword.Length > 0 && PassDeleteCheck.IsChecked != true
            && PassBox.Password.Length == 0 && _saved.SmtpTarget != InputTarget())
        { error = "SMTP サーバー・ポート・暗号化・ユーザー名のどれかが変わったため、パスワードを入力し直してください。"; return null; }
        return new WatchEmailConfig(host, port, SslCheck.IsChecked == true, UserBox.Text.Trim(), EffectivePassword(), from, to);
    }

    /// <summary>暗号化なしで送るときは、確かめてから</summary>
    private bool ConfirmPlainSmtp()
        => SslCheck.IsChecked == true || RetroMessage.Show(this,
            "暗号化（SSL）がオフです。メールの内容やパスワードが、暗号化されずに流れる可能性があります。\nこのまま続けますか？",
            "ウォッチの通知先の設定", true, defaultNo: true);

    private void TestEmail_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var cfg = ReadEmail(out var error);
        if (cfg == null) { RetroMessage.Show(this, error, "ウォッチの通知先の設定"); return; }
        if (!ConfirmPlainSmtp()) return;
        TestEmailBtn.IsEnabled = false;
        try
        {
            var err = await WatchNotifier.SendEmailAsync(cfg, "NetCompass: テスト通知", "NetCompass のウォッチの通知先のテストです。このメールが届いていれば、設定は正しく動いています。");
            RetroMessage.Show(this, err == null ? "テストメールを送りました。届いているか、受信箱を確かめてください。" : "送れませんでした。\n" + err, "ウォッチの通知先の設定");
        }
        finally { TestEmailBtn.IsEnabled = true; }
    }, "WatchNotifySettingsWindow.TestEmail_Click");

    private void TestHook_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var url = EffectiveHookUrl();
        if (!WatchNotifier.TryValidateWebhook(HookKind, url, out var verr)) { RetroMessage.Show(this, verr, "ウォッチの通知先の設定"); return; }
        TestHookBtn.IsEnabled = false;
        try
        {
            var err = await WatchNotifier.SendWebhookAsync(HookKind, url, "NetCompass のウォッチの通知先のテストです。このメッセージが見えていれば、設定は正しく動いています。");
            RetroMessage.Show(this, err == null ? "テストを送りました。チャンネルに届いているか確かめてください。" : "送れませんでした。\n" + err, "ウォッチの通知先の設定");
        }
        finally { TestHookBtn.IsEnabled = true; }
    }, "WatchNotifySettingsWindow.TestHook_Click");

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        bool emailOn = EmailCheck.IsChecked == true, hookOn = HookCheck.IsChecked == true;
        string hookUrl = EffectiveHookUrl();
        // 新しく入力していなければ、保存済みのパスワードと送信先の組をそのまま残す（ここで新しい送信先に結び付けない）
        bool delete = PassDeleteCheck.IsChecked == true, typed = PassBox.Password.Length > 0;
        string password = delete ? "" : typed ? PassBox.Password : _saved.SmtpPassword;
        string target = delete ? "" : typed ? InputTarget() : _saved.SmtpTarget;

        // オンにした通知先は、設定が正しいことを確かめてから保存する（オフのときは、書きかけでもそのまま残す）
        WatchEmailConfig? mail = ReadEmail(out var mailError);
        if (emailOn && mail == null) { RetroMessage.Show(this, mailError, "ウォッチの通知先の設定"); return; }
        if (emailOn && !ConfirmPlainSmtp()) return;
        if (hookOn && !WatchNotifier.TryValidateWebhook(HookKind, hookUrl, out var hookError)) { RetroMessage.Show(this, hookError, "ウォッチの通知先の設定"); return; }
        if (hookUrl.Length > 0 && !hookOn && !WatchNotifier.TryValidateWebhook(HookKind, hookUrl, out _))
        {
            RetroMessage.Show(this, "Webhook の URL が、選んだ送り先（" + HookKind + "）の形ではありません。URL を直すか、「保存済みの URL を削除」にチェックを入れてください。", "ウォッチの通知先の設定");
            return;
        }

        // 秘密の情報を先に保存する（保存できなければ、設定も変えない）
        if (!WatchNotifySecret.Save(new WatchNotifySecrets(password, hookUrl, target)))
        {
            RetroMessage.Show(this, "パスワード・URL を暗号化して保存できませんでした。設定は変更していません。", "ウォッチの通知先の設定");
            return;
        }

        var d = App.Settings.Data;
        d.WatchToastEnabled = ToastCheck.IsChecked == true;
        d.WatchEmailEnabled = emailOn;
        d.WatchEmailHost = HostBox.Text.Trim();
        d.WatchEmailPort = int.TryParse(PortBox.Text.Trim(), out var port) ? port : d.WatchEmailPort;
        d.WatchEmailSsl = SslCheck.IsChecked == true;
        d.WatchEmailUser = UserBox.Text.Trim();
        d.WatchEmailFrom = FromBox.Text.Trim();
        d.WatchEmailTo = ToBox.Text.Trim();
        d.WatchWebhookEnabled = hookOn;
        d.WatchWebhookKind = HookKind;
        d.WatchNotifyIncludeText = IncludeTextCheck.IsChecked == true;
        d.WatchNotifyScreenshot = ScreenshotCheck.IsChecked == true;
        App.Settings.Save();

        if (!d.WatchToastEnabled && !emailOn && !hookOn && d.WatchNotify)
            RetroMessage.Show(this, "通知先がすべてオフです。変化があっても、どこにも通知されません（通知の履歴には残ります）。", "ウォッチの通知先の設定");
        SubWindow.Accept(this);
    }
}
