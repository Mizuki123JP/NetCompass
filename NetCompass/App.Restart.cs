using System.Diagnostics;
using System.IO;

namespace NetCompass;

public partial class App
{
    /// <summary>セーフモード（--safe 付きの起動）。ユーザースクリプト・要素の非表示・追加の起動オプションを使わない。設定は書き換えない</summary>
    internal static bool SafeMode { get; } = Environment.GetCommandLineArgs().Contains("--safe");

    /// <summary>
    /// NetCompass を終了して、同じ場所の NetCompass.exe を起動し直す（設定・データのインポートの反映用）。
    /// 新しいプロセスには「--wait-pid=いまのプロセスID」を渡し、こちらが終了（保存を終えて、1プロセスだけの印を手放す）するのを
    /// 待ってから起動の処理に進んでもらう（DataBackup.PrepareStartup）。起動できなかったときは終了せず false を返す
    /// </summary>
    internal static bool RestartApp(bool safe = false)
    {
        // 呼び出し側で先に確かめておく（取りやめたときに「再起動できなかった」と扱わないように）。ここは念のため
        if (!ConfirmAbortDownloads()) return false;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            };
            psi.ArgumentList.Add("--wait-pid=" + Environment.ProcessId);
            if (safe) psi.ArgumentList.Add("--safe");
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            Program.LogIgnored("App.RestartApp", ex);
            return false;
        }
        QuitNow();   // 保存は OnExit の FlushStores が行う
        return true;
    }
}
