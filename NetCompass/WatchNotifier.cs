using System.Net.Http;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace NetCompass;

/// <summary>メールの送信設定（パスワードを含むので、保存せず、送るときだけ組み立てる）</summary>
public sealed record WatchEmailConfig(string Host, int Port, bool Ssl, string User, string Password, string From, string To);

/// <summary>
/// ウォッチの変更通知を、設定した通知先（画面の通知・メール・Webhook）へ送る。送った結果は、通知の履歴（WatchNotifyLog）に残す。
///  ・画面の通知: これまでどおり WatchToast
///  ・メール: SMTP（STARTTLS）。1件ずつ順番に送る
///  ・Webhook: Discord / Slack の Incoming Webhook に、JSON を POST する。1件ずつ、少し間をあけて送る（送りすぎで止められないように）
/// 送信は画面を止めないよう、バックグラウンドで行う。失敗しても、ほかの通知先や、ウォッチの確認は止めない。
/// 秘密の情報（メールのパスワード・Webhook の URL）は、履歴にもログにも残さない
/// </summary>
public static class WatchNotifier
{
    private const string LostText = "監視している場所が見つかりません。ページの作りが変わった可能性があります。";
    private const string ErrorText = "ページを読み込めない状態が続いています。URL・ネットワーク・サイトの状態を確認してください。";
    private const int MaxExternalChars = 1500;

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };
    private static readonly SemaphoreSlim MailGate = new(1, 1);
    private static readonly SemaphoreSlim HookGate = new(1, 1);

    // ───────── 通知を出す ─────────

    /// <summary>変化・見つからないの通知を、設定した通知先へ送り、履歴に残す（UI スレッドから呼ぶ。通知が全体でオフのときは呼ばない）</summary>
    internal static void Dispatch(WatchItem item, string kind, string before, string after, (string Text, Action Run)[] actions, WatchShotResult? shot = null)
    {
        var cfg = App.Settings.Data;
        string? fixedText = kind == WatchNotifyEntry.KindLost ? LostText : kind == WatchNotifyEntry.KindError ? ErrorText : null;
        var title = "ウォッチ: " + item.Label;
        var entry = new WatchNotifyEntry
        {
            Time = WatchStore.Now(),
            WatchId = item.Id,
            Label = item.Label,
            Url = item.Url,
            Kind = kind,
            Before = before,
            After = after,
            WebhookKind = cfg.WatchWebhookKind,
        };
        // スクリーンショット（変化の通知で、設定がオンのときだけ）。撮れなかったときも、文字の通知はそのまま送る
        byte[]? image = null;
        if (kind == WatchNotifyEntry.KindChanged && cfg.WatchNotifyScreenshot && (cfg.WatchEmailEnabled || cfg.WatchWebhookEnabled))
        {
            image = shot?.Image;
            entry.Screenshot = image != null ? "撮影済み（" + (image.Length / 1024 + 1) + " KB）"
                : "撮れませんでした: " + (shot == null ? "画像を取得できませんでした" : shot.Error);
        }

        if (cfg.WatchToastEnabled)
        {
            entry.Toast = "表示";
            WatchToast.Notify(title, fixedText ?? "前: " + before + "\n今: " + after, actions);
        }

        WatchEmailConfig? mail = null;
        string? hookUrl = null;
        if (cfg.WatchEmailEnabled)
        {
            mail = LoadEmailConfig(cfg, out var err);
            entry.Email = mail != null ? WatchNotifyEntry.Sending : "失敗: " + err;
        }
        if (cfg.WatchWebhookEnabled)
        {
            var url = WatchNotifySecret.Load().WebhookUrl;
            if (TryValidateWebhook(cfg.WatchWebhookKind, url, out var err)) { hookUrl = url; entry.Webhook = WatchNotifyEntry.Sending; }
            else entry.Webhook = "失敗: " + err;
        }

        WatchNotifyLog.Add(entry);

        if (mail == null && hookUrl == null) return;
        var text = BuildExternalText(item, fixedText, before, after, cfg.WatchNotifyIncludeText);
        var kindName = cfg.WatchWebhookKind;
        if (mail != null) _ = DeliverEmailAsync(entry.Id, mail, title, text, image);
        if (hookUrl != null) _ = DeliverWebhookAsync(entry.Id, kindName, hookUrl, text, image);
    }

    /// <summary>
    /// メールを送る。画像があれば添付して送り、添付付きで送れなかったときは、画像なしでもう一度送る（文字の通知を必ず届けるため）
    /// </summary>
    private static async Task DeliverEmailAsync(string id, WatchEmailConfig mail, string subject, string text, byte[]? image)
    {
        string? err, note = null;
        if (image != null)
        {
            err = await SendEmailAsync(mail, subject, text, image);
            if (err == null) note = "（画像を添付）";
            else
            {
                var imageErr = err;
                err = await SendEmailAsync(mail, subject, text);
                note = "（画像は添付できませんでした: " + imageErr + "）";
            }
        }
        else err = await SendEmailAsync(mail, subject, text);
        await ReportAsync(id, e => e.Email = err == null ? WatchNotifyEntry.Sent + note : "失敗: " + err);
    }

    /// <summary>
    /// Webhook に送る。Discord は画像を添付して送り、送れなかったときは画像なしでもう一度送る。
    /// Slack の Incoming Webhook はファイルを受け取れないので、文字だけを送る
    /// </summary>
    private static async Task DeliverWebhookAsync(string id, string kind, string url, string text, byte[]? image)
    {
        string? err, note = null;
        if (image != null && kind != "Slack")
        {
            err = await SendWebhookAsync(kind, url, text, image);
            if (err == null) note = "（画像を添付）";
            else
            {
                var imageErr = err;
                err = await SendWebhookAsync(kind, url, text);
                note = "（画像は添付できませんでした: " + imageErr + "）";
            }
        }
        else
        {
            err = await SendWebhookAsync(kind, url, text);
            if (image != null) note = "（Slack は画像の添付に対応していないため、文字だけ送りました）";
        }
        await ReportAsync(id, e => e.Webhook = err == null ? WatchNotifyEntry.Sent + note : "失敗: " + err);
    }

    /// <summary>送った結果を、履歴に書く（画面スレッドで）。アプリの終了中などで書けないときは、黙って諦める</summary>
    private static async Task ReportAsync(string id, Action<WatchNotifyEntry> edit)
    {
        try
        {
            var d = Application.Current?.Dispatcher;
            if (d == null || d.HasShutdownStarted) return;
            await d.InvokeAsync(() => WatchNotifyLog.Update(id, edit));
        }
        catch (Exception ex) { Program.LogIgnored("WatchNotifier.ReportAsync", ex); }
    }

    // ───────── 本文 ─────────

    private static string Plain(string s) => s.Replace(WatchDiff.MarkStart.ToString(), "【").Replace(WatchDiff.MarkEnd.ToString(), "】");

    /// <summary>メール・Webhook の本文（ウォッチの名前・ページのURL・変わったところの抜粋）</summary>
    private static string BuildExternalText(WatchItem item, string? fixedText, string before, string after, bool includeText)
    {
        var sb = new StringBuilder();
        sb.Append("ウォッチ: ").Append(item.Label).Append('\n');
        sb.Append(item.Url).Append('\n');
        if (fixedText != null) sb.Append(fixedText);
        else if (includeText) sb.Append("前: ").Append(Plain(before)).Append("\n今: ").Append(Plain(after));
        else sb.Append("ページの内容が変わりました。");
        return Cut(sb.ToString(), MaxExternalChars);
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] + "…" : s;

    private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ").Trim();

    // ───────── メール ─────────

    /// <summary>設定と保存済みのパスワードから、送信設定を組み立てる。足りないときは null（error に理由）</summary>
    internal static WatchEmailConfig? LoadEmailConfig(SettingsData cfg, out string error)
    {
        error = "";
        if (cfg.WatchEmailHost.Length == 0 || cfg.WatchEmailFrom.Length == 0 || cfg.WatchEmailTo.Length == 0)
        { error = "メールの設定（サーバー・差出人・宛先）が足りません"; return null; }
        WatchNotifySecret.BindLegacy(cfg);
        var secret = WatchNotifySecret.Load();
        bool match = secret.SmtpTarget == WatchNotifySecret.TargetOf(cfg.WatchEmailHost, cfg.WatchEmailPort, cfg.WatchEmailSsl, cfg.WatchEmailUser);
        // パスワードは、入力したときと同じ送信先にだけ使う（設定の差し替えで、別のサーバーに送られないように）
        if (!match && cfg.WatchEmailUser.Length > 0 && secret.SmtpPassword.Length > 0)
        { error = "メールの送信先の設定が変わったため、パスワードを入力し直してください"; return null; }
        return new WatchEmailConfig(cfg.WatchEmailHost, cfg.WatchEmailPort, cfg.WatchEmailSsl, cfg.WatchEmailUser,
            match ? secret.SmtpPassword : "", cfg.WatchEmailFrom, cfg.WatchEmailTo);
    }

    internal static IEnumerable<string> SplitAddresses(string to)
        => to.Split(new[] { ',', ';', '、', '；', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>メールを送る。成功したら null、失敗したら理由を返す（1件ずつ順番に送る）</summary>
    internal static async Task<string?> SendEmailAsync(WatchEmailConfig c, string subject, string body, byte[]? image = null)
    {
        await MailGate.WaitAsync();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var client = new SmtpClient(c.Host, c.Port) { EnableSsl = c.Ssl, DeliveryMethod = SmtpDeliveryMethod.Network };
            if (c.User.Length > 0) client.Credentials = new NetworkCredential(c.User, c.Password);
            using var msg = new MailMessage
            {
                From = new MailAddress(c.From),
                Subject = OneLine(subject),
                Body = body,
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8,
            };
            if (image != null)
                msg.Attachments.Add(new Attachment(new System.IO.MemoryStream(image), "screenshot.jpg", "image/jpeg"));   // MailMessage を破棄すると、ストリームも閉じる
            int n = 0;
            foreach (var addr in SplitAddresses(c.To)) { msg.To.Add(new MailAddress(addr)); n++; }
            if (n == 0) return "宛先がありません";
            await client.SendMailAsync(msg, cts.Token);
            return null;
        }
        catch (OperationCanceledException) { return "時間内に送信できませんでした"; }
        catch (FormatException) { return "メールアドレスの形式が正しくありません"; }
        catch (Exception ex)
        {
            Program.LogIgnored("WatchNotifier.SendEmailAsync", ex);
            return Cut(OneLine(ex.GetBaseException().Message), 160);
        }
        finally { MailGate.Release(); }
    }

    // ───────── Webhook ─────────

    /// <summary>
    /// Webhook の URL を確かめる。https で、種類（Discord / Slack）に合ったサーバーのものだけ受け付ける
    /// （URL の貼り間違いで、関係のないサーバーへ通知の内容を送ってしまわないため）
    /// </summary>
    internal static bool TryValidateWebhook(string kind, string url, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(url)) { error = "Webhook の URL が設定されていません"; return false; }
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
        { error = "Webhook の URL は https:// で始まるものを指定してください"; return false; }
        var host = u.Host.ToLowerInvariant();
        if (kind == "Slack")
        {
            if (host != "hooks.slack.com" || !u.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal))
            { error = "Slack の Incoming Webhook の URL（https://hooks.slack.com/services/...）を指定してください"; return false; }
        }
        else
        {
            bool okHost = host is "discord.com" or "discordapp.com" or "ptb.discord.com" or "canary.discord.com";
            if (!okHost || !u.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal))
            { error = "Discord の Webhook の URL（https://discord.com/api/webhooks/...）を指定してください"; return false; }
        }
        return true;
    }

    private static string SlackEscape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>Webhook に送る。成功したら null、失敗したら理由を返す（1件ずつ、少し間をあけて送る）</summary>
    internal static async Task<string?> SendWebhookAsync(string kind, string url, string text, byte[]? image = null)
    {
        if (!TryValidateWebhook(kind, url, out var verr)) return verr;
        await HookGate.WaitAsync();
        try
        {
            // @everyone などのメンションは、通知の本文に含まれていても働かないようにする
            var payload = kind == "Slack"
                ? JsonSerializer.Serialize(new { text = SlackEscape(Cut(text, 2900)) })
                : JsonSerializer.Serialize(new { content = Cut(text, 1900), username = "NetCompass", allowed_mentions = new { parse = Array.Empty<string>() } });
            using var req = new HttpRequestMessage(HttpMethod.Post, url.Trim());
            if (image != null && kind != "Slack")
            {
                // Discord: 本文（payload_json）と画像を multipart/form-data で送る
                var form = new MultipartFormDataContent();
                form.Add(new StringContent(payload, Encoding.UTF8, "application/json"), "payload_json");
                var file = new ByteArrayContent(image);
                file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                form.Add(file, "files[0]", "screenshot.jpg");
                req.Content = form;
            }
            else req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var res = await Http.SendAsync(req);
            if (res.IsSuccessStatusCode) return null;
            int code = (int)res.StatusCode;
            return code switch
            {
                413 => "画像が大きすぎます（HTTP 413）",
                429 => "送信が多すぎます（HTTP 429）。しばらくしてからもう一度お試しください",
                401 or 403 or 404 => $"URL が正しくない、または無効になっています（HTTP {code}）",
                _ => $"HTTP {code}",
            };
        }
        catch (TaskCanceledException) { return "時間内に送信できませんでした"; }
        catch (HttpRequestException ex)
        {
            Program.LogIgnored("WatchNotifier.SendWebhookAsync", ex);
            return "通信できませんでした（" + Cut(OneLine(ex.Message), 100) + "）";
        }
        catch (Exception ex)
        {
            Program.LogIgnored("WatchNotifier.SendWebhookAsync", ex);
            return Cut(OneLine(ex.GetBaseException().Message), 160);
        }
        finally
        {
            try { await Task.Delay(1000); } catch (Exception ex) { Program.LogIgnored("WatchNotifier.SendWebhookAsync", ex); }
            HookGate.Release();
        }
    }
}
