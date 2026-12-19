using Microsoft.Win32;

namespace NetCompass;

/// <summary>
/// Windows にログインしたとき、ウィンドウを開かずに NetCompass を起動して、ウォッチ／公式お知らせのバックグラウンド処理を始める仕組み。
/// 現在のユーザーの自動起動（HKCU の Run）に「NetCompass.exe --watch-background」を登録する（管理者権限は要らない）。
/// ウォッチまたは公式お知らせのバックグラウンド受信が有効なときに登録する。
/// </summary>
public static class WatchAutoStart
{
    public const string Arg = "--watch-background";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NetCompassWatch";

    private static string? Command()
    {
        var exe = Environment.ProcessPath;
        return string.IsNullOrEmpty(exe) ? null : $"\"{exe}\" {Arg}";
    }

    /// <summary>登録する／解除する。できたら true</summary>
    public static bool Apply(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key == null) return false;
            if (enable)
            {
                var cmd = Command();
                if (cmd == null) return false;
                key.SetValue(ValueName, cmd, RegistryValueKind.String);
            }
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("WatchAutoStart.Apply", ex); return false; }
    }

    /// <summary>設定がオンなら、登録された場所（exe の置き場所）が今と違っていれば直す。オフなら登録を消す。起動のたびに呼ぶ</summary>
    public static void Sync()
    {
        try
        {
            var cfg = App.Settings.Data;
            bool enabled = cfg.WatchAutoStart || (cfg.AnnouncementsEnabled && cfg.AnnouncementKeepRunning);
            if (!enabled)
            {
                // 初期値に戻す・バックアップ復元などで設定がオフになっても、レジストリに残った登録を消す
                using var runKey = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
                if (runKey?.GetValue(ValueName) != null) Apply(false);
                return;
            }
            var cmd = Command();
            if (cmd == null) return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            if (key?.GetValue(ValueName) as string != cmd) Apply(true);
        }
        catch (Exception ex) { Program.LogIgnored("WatchAutoStart.Sync", ex); }
    }
}
