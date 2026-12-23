using System.IO;

namespace NetCompass;

/// <summary>
/// 「ログイン状態がすべて消えた」ときに原因を調べるための記録（%LocalAppData%\NetCompass\login-diag.log）。
/// 起動時の Cookie の保存ファイルの状態と、NetCompass が Cookie を消した操作を残す。Cookie の中身は書かない
/// </summary>
internal static class LoginDiag
{
    private static readonly string LogPath = Path.Combine(JsonFile.Dir, "login-diag.log");

    public static void Note(string message)
    {
        try
        {
            Directory.CreateDirectory(JsonFile.Dir);
            Program.AppendLogLimited(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\r\n");
        }
        catch (Exception ex) { Program.LogIgnored("LoginDiag.Note", ex); }
    }

    /// <summary>WebView2 を起動する前に呼ぶ</summary>
    public static void RecordStartup(string userDataDir)
    {
        try
        {
            var root = Path.Combine(userDataDir, "EBWebView");
            Note($"起動: ユーザー={Environment.UserName} 保存先={userDataDir}\r\n"
                + $"  終了時にCookieを削除={App.Settings.Data.ClearCookiesOnExit} "
                + $"削除の予約={File.Exists(Path.Combine(JsonFile.Dir, "clear-webview-data.flag"))}\r\n"
                + $"  Local State: {Describe(Path.Combine(root, "Local State"))}\r\n"
                + $"  Cookies: {Describe(Path.Combine(root, "Default", "Network", "Cookies"))}");
        }
        catch (Exception ex) { Program.LogIgnored("LoginDiag.RecordStartup", ex); }
    }

    private static string Describe(string path)
    {
        var f = new FileInfo(path);
        return f.Exists
            ? $"作成 {f.CreationTime:yyyy-MM-dd HH:mm:ss} / 更新 {f.LastWriteTime:yyyy-MM-dd HH:mm:ss} / {f.Length} バイト"
            : "ファイルなし";
    }
}
