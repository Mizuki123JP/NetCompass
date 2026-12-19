using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;

namespace NetCompass;

/// <summary>
/// コピーしたパスワードを、NetCompass を終了したあとでも、決めた時間でクリップボードから消すための小さな別プロセス。
/// パスワードのコピー時に、自分自身（NetCompass.exe）を「--clear-clipboard=消す時刻」付きで画面なしで起動し、
/// パスワードは標準入力で渡す（コマンドラインやファイルには、パスワードを残さない）。
/// 起動された側は、時刻まで待ち、クリップボードの中身がまだ同じパスワードのときだけ消して、終了する
/// </summary>
internal static class ClipboardWiper
{
    public const string Arg = "--clear-clipboard=";
    private const int MaxWaitSeconds = 120;   // 渡された時刻がおかしくても、これ以上は待たない

    /// <summary>コピーの直後に呼ぶ。起動できなくても、アプリ内のタイマーが（動作中なら）消すので、失敗は記録だけにする</summary>
    public static void Start(string password, int seconds)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || string.IsNullOrEmpty(password)) return;
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(false),
                WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            };
            psi.ArgumentList.Add(Arg + DateTime.UtcNow.AddSeconds(seconds).Ticks);
            using var p = Process.Start(psi);
            if (p == null) return;
            p.StandardInput.Write(password);
            p.StandardInput.Close();
        }
        catch (Exception ex) { Program.LogIgnored("ClipboardWiper.Start", ex); }
    }

    /// <summary>起動時の引数にあれば、この別プロセスとして動く（true を返したら、アプリ本体は起動しない）</summary>
    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        var a = args.Skip(1).FirstOrDefault(x => x.StartsWith(Arg, StringComparison.Ordinal));
        if (a == null) return false;
        try
        {
            string password;
            using (var stdin = Console.OpenStandardInput())
            using (var ms = new MemoryStream())
            {
                stdin.CopyTo(ms);
                password = new UTF8Encoding(false).GetString(ms.ToArray());
            }
            if (password.Length == 0) return true;

            var now = DateTime.UtcNow;
            var due = long.TryParse(a[Arg.Length..], out var ticks) ? new DateTime(Math.Clamp(ticks, now.Ticks, now.AddSeconds(MaxWaitSeconds).Ticks), DateTimeKind.Utc) : now;
            var wait = due - now;
            if (wait > TimeSpan.Zero) Thread.Sleep(wait);

            // 他のアプリがクリップボードを使っている間は失敗するので、少し待って数回やり直す
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    // 同じパスワードのままのときだけ消す（別の内容に変わっていたら、ユーザーが別のものをコピーしたので、触らない）
                    if (Clipboard.ContainsText() && Clipboard.GetText() == password) Clipboard.Clear();
                    return true;
                }
                catch (Exception) { Thread.Sleep(200); }
            }
        }
        catch (Exception ex) { exitCode = 1; Program.LogIgnored("ClipboardWiper.TryRun", ex); }
        return true;
    }
}
