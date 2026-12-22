using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NetCompass;

/// <summary>ウォッチの通知先の秘密の情報（メールのパスワード・Webhook の URL）。どちらも空のときは「未設定」</summary>
/// <summary>SmtpTarget は、パスワードを入力したときの送信先（サーバー・ポート・暗号化・ユーザー名）</summary>
public sealed record WatchNotifySecrets(string SmtpPassword, string WebhookUrl, string SmtpTarget = "");

/// <summary>
/// ウォッチの通知先の秘密の情報の保管庫。Windows DPAPI（このWindowsユーザーだけが復号できる）で暗号化して、
/// settings.json とは別のファイル（watchnotify.key）に保存する。平文はファイルにもログにも残さない。
/// （Webhook の URL は、知っていれば誰でもそのチャンネルへ投稿できるので、パスワードと同じ扱いにしている）
/// 暗号化されていて他のパソコンでは使えないので、設定・データのバックアップには入れない
/// </summary>
public static class WatchNotifySecret
{
    private static readonly string PathName = Path.Combine(JsonFile.Dir, "watchnotify.key");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NetCompass.WatchNotify.v1");

    private sealed class Box
    {
        public string SmtpPassword { get; set; } = "";
        public string WebhookUrl { get; set; } = "";
        public string SmtpTarget { get; set; } = "";
    }

    /// <summary>保存済みの内容（無い・復号できないときは、どちらも空）。呼ぶたびに読むので、長くメモリに持たないこと</summary>
    public static WatchNotifySecrets Load()
    {
        try
        {
            if (!File.Exists(PathName)) return new WatchNotifySecrets("", "");
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(PathName), Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var box = JsonSerializer.Deserialize<Box>(Encoding.UTF8.GetString(plain)) ?? new Box();
                return new WatchNotifySecrets(box.SmtpPassword ?? "", box.WebhookUrl ?? "", box.SmtpTarget ?? "");
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
        catch (Exception ex) { Program.LogIgnored("WatchNotifySecret.Load", ex); return new WatchNotifySecrets("", ""); }   // 例外の内容に秘密は含まれない
    }

    /// <summary>暗号化して保存する。どちらも空ならファイルを削除する。成功したら true</summary>
    public static bool Save(WatchNotifySecrets s)
    {
        try
        {
            if (s.SmtpPassword.Length == 0 && s.WebhookUrl.Length == 0) { Delete(); return true; }
            var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Box { SmtpPassword = s.SmtpPassword, WebhookUrl = s.WebhookUrl, SmtpTarget = s.SmtpTarget }));
            try
            {
                var enc = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                JsonFile.WriteAtomic(PathName, enc);   // 一時ファイルに書いてから置き換える
            }
            finally { Array.Clear(plain, 0, plain.Length); }
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("WatchNotifySecret.Save", ex); return false; }
    }

    public static string TargetOf(string? host, int port, bool ssl, string? user)
        => $"{(host ?? "").Trim().ToLowerInvariant()}\n{port}\n{ssl}\n{(user ?? "").Trim()}";

    /// <summary>以前の版で保存したパスワード（送信先の記録が無い）を、渡した設定の送信先に結び付ける</summary>
    public static void BindLegacy(SettingsData cfg)
    {
        var s = Load();
        if (s.SmtpPassword.Length == 0 || s.SmtpTarget.Length > 0) return;
        Save(s with { SmtpTarget = TargetOf(cfg.WatchEmailHost, cfg.WatchEmailPort, cfg.WatchEmailSsl, cfg.WatchEmailUser) });
    }

    public static void Delete()
    {
        try { if (File.Exists(PathName)) File.Delete(PathName); }
        catch (Exception ex) { Program.LogIgnored("WatchNotifySecret.Delete", ex); }
    }
}
