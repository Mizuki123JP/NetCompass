using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>
/// 起動の入り口。起動中（静的な初期化・XAMLの読み込み・最初のウィンドウの作成）に起きたエラーも、
/// 何も表示されないまま終了せず、内容を画面に出して crash.log に残す
/// </summary>
public static class Program
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetCompass", "crash.log");

    // ───────── 動作中のエラーの通知をまとめるための状態 ─────────
    private static readonly object LogGate = new();
    private static readonly object Gate = new();
    /// <summary>エラーの種類ごとの発生回数（ログを短くするため）</summary>
    private static readonly Dictionary<string, int> Counts = new();
    /// <summary>すでに画面で知らせた種類</summary>
    private static readonly HashSet<string> Notified = new();
    private static bool _notifying;                       // ダイアログを出す予定、または表示中
    private static DateTime _lastNotifiedUtc = DateTime.MinValue;
    private static int _suppressed;                       // 通知せずログだけにした件数
    private static readonly TimeSpan NotifyInterval = TimeSpan.FromSeconds(30);

    [STAThread]
    public static int Main()
    {
        // コピーしたパスワードを消すだけの別プロセスとして起動されたとき（NetCompass を終了したあとも、時間が来たら消すため）
        if (ClipboardWiper.TryRun(Environment.GetCommandLineArgs(), out var wipeExit)) return wipeExit;
        // 本体にも固有の AppUserModelID を付ける。付けないと、同じ exe を指す PWA のショートカット（最後に作ったもの）の
        // アイコンが、タスクバーの NetCompass に使われてしまう。ウィンドウを作る前に呼ぶ必要がある
        WinProps.SetProcessAppId();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report("未処理のエラー", e.ExceptionObject as Exception);
        // 更新の入れ替え役として起動されたとき（展開した新しい版）は、アプリ本体を起動せずに、ファイルの入れ替えだけを行う
        var cmdLine = Environment.GetCommandLineArgs();
        if (!Updater.PrepareStartup()) return 0;
        try
        {
            var app = new App();
            app.InitializeComponent();
            var result = app.Run();
            if (result != 0) Updater.RecoverAfterStartupFailure();
            return result;
        }
        catch (Exception ex)
        {
            Updater.RecoverAfterStartupFailure();
            Report("起動中のエラー", ex);
            return 1;
        }
    }

    /// <summary>
    /// エラーの内容を crash.log に追記し、その場でメッセージを出して知らせる。
    /// 終了する直前のエラーや、メニューなど操作の結果として1回だけ知らせたいエラー用
    /// </summary>
    public static void Report(string where, Exception? ex)
    {
        WriteLog(where, ex, 1);
        try
        {
            ShowDialog(where, ex, 0);
        }
        catch { }
    }

    /// <summary>
    /// 動作中に裏で起きたエラー用（async void・タイマー・WebView2 の破棄直後の例外など）。
    /// ログには毎回残すが、画面での通知は次の条件のときだけ行う:
    ///  ・まだ知らせていない種類のエラーである
    ///  ・ダイアログが表示中（または表示待ち）ではない
    ///  ・前回の通知から一定時間（30秒）以上たっている
    /// 通知しなかった件数は、次に出すダイアログの中でまとめて知らせる
    /// </summary>
    public static void ReportBackground(string where, Exception? ex)
    {
        var sig = Signature(ex);
        int n;
        lock (Gate) { Counts.TryGetValue(sig, out n); Counts[sig] = ++n; }
        WriteLog(where, ex, n);

        bool notify;
        lock (Gate)
        {
            notify = !Notified.Contains(sig) && !_notifying
                     && DateTime.UtcNow - _lastNotifiedUtc >= NotifyInterval;
            if (notify) { Notified.Add(sig); _notifying = true; }
            else _suppressed++;
        }
        if (!notify) return;

        try
        {
            var d = Application.Current?.Dispatcher;
            if (d == null || d.HasShutdownStarted) { EndNotify(); return; }
            // 例外の処理の途中で、メッセージの待ち受けを始めないよう、いったん戻ってから出す
            d.BeginInvoke(new Action(() =>
            {
                try
                {
                    int others;
                    lock (Gate) { others = _suppressed; _suppressed = 0; }
                    ShowDialog(where, ex, others, repeatsLogged: true);
                }
                catch { }
                finally { EndNotify(); }
            }), DispatcherPriority.Background);
        }
        catch { EndNotify(); }
    }

    /// <summary>
    /// 起きても続けて大丈夫なエラーか（WebView2 の破棄直後・キャンセル・ファイル操作や通信の失敗）。
    /// これ以外は、画面の途中の処理が中断されて状態が中途半端になっているおそれがある
    /// </summary>
    internal static bool IsBenign(Exception? ex)
    {
        var b = ex?.GetBaseException();
        if (b == null) return false;
        if (b is OperationCanceledException or ObjectDisposedException
            or System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.InvalidComObjectException
            or IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException)
            return true;
        return b.StackTrace?.Contains("Microsoft.Web.WebView2", StringComparison.Ordinal) == true;
    }

    private static bool _unexpectedShowing;
    private static readonly Dictionary<string, DateTime> ContinuedAt = new();
    private static readonly TimeSpan ContinuedQuiet = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 続けてよいと言い切れないエラー用。毎回ログに残し、通知の間隔や「同じ種類は1回だけ」の制限なしで画面に出して、
    /// 「保存して終了」か「このまま続ける」かを選んでもらう。保存して終了するなら true。
    ///  ・ダイアログの表示中に起きたエラーは、ログだけにして続ける（ダイアログが重なるのを防ぐ）
    ///  ・「続ける」を選んだ種類のエラーは、5分間は画面に出さない（毎回聞かれ続けないように）
    /// </summary>
    internal static bool ReportUnexpected(string where, Exception? ex)
    {
        var sig = Signature(ex);
        int n;
        lock (Gate) { Counts.TryGetValue(sig, out n); Counts[sig] = ++n; }
        WriteLog(where, ex, n);
        lock (Gate)
        {
            if (_unexpectedShowing) return false;
            if (ContinuedAt.TryGetValue(sig, out var t) && DateTime.UtcNow - t < ContinuedQuiet) return false;
            _unexpectedShowing = true;
        }
        try
        {
            var msg = ex?.GetBaseException().Message ?? "不明なエラー";
            var r = MessageBox.Show(
                $"{where}\r\n\r\n{msg}\r\n\r\nこのまま続けると、画面の状態が中途半端になり、動作が不安定になることがあります。\r\n"
                + $"保存して終了しますか？\r\n\r\n「はい」: 保存して終了\r\n「いいえ」: このまま続ける\r\n\r\n詳細は次のファイルに保存しました:\r\n{LogPath}",
                "NetCompass", MessageBoxButton.YesNo, MessageBoxImage.Error, MessageBoxResult.Yes);
            if (r == MessageBoxResult.Yes) return true;
            lock (Gate) ContinuedAt[sig] = DateTime.UtcNow;
            return false;
        }
        catch { return false; }
        finally { lock (Gate) _unexpectedShowing = false; }
    }

    /// <summary>画面には出さず、crash.log にだけ残す（回収されたタスクの例外など）</summary>
    public static void LogOnly(string where, Exception? ex)
    {
        var sig = Signature(ex);
        int n;
        lock (Gate) { Counts.TryGetValue(sig, out n); Counts[sig] = ++n; }
        WriteLog(where, ex, n);
    }

    // ───────── 「失敗しても動作を続ける」箇所のエラーの記録 ─────────
    private static readonly string IgnoredLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetCompass", "ignored.log");
    private static readonly Dictionary<string, int> IgnoredCounts = new();
    private const int IgnoredFullLogTimes = 3;      // 同じ場所・同じ種類のエラーは、最初の3回だけ詳しく残す
    private const int IgnoredThenEvery = 100;       // そのあとは、100回に1回だけ1行で残す
    private const long IgnoredMaxBytes = 512 * 1024;

    /// <summary>
    /// 「失敗しても無視して続ける」ことにしている処理で起きたエラーを、画面には出さず ignored.log にだけ残す。
    /// 以前は、こうした箇所のエラーはどこにも残らず、「たまに動かない」原因を後から調べられなかった。
    ///  ・WebView2 の破棄直後など、起きて当然のエラーもここに入る。本当の異常は crash.log に残るので、ファイルを分けてある
    ///  ・1分ごとの処理などが失敗し続けても大きくならないよう、同じ場所・同じ種類は最初の3回だけ詳しく、そのあとは100回に1回だけ残す
    ///  ・ログは 512KB を超えたら ignored.log.old に切り替える（古いほうは1つだけ残す）
    ///  ・ここで起きたエラーは、さらに無視する（記録の失敗で本来の処理を止めない）
    /// </summary>
    public static void LogIgnored(string where, Exception? ex)
    {
        try
        {
            var key = where + "|" + Signature(ex);
            int n;
            lock (Gate) { IgnoredCounts.TryGetValue(key, out n); IgnoredCounts[key] = ++n; }
            bool full = n <= IgnoredFullLogTimes;
            if (!full && n % IgnoredThenEvery != 0) return;

            var b = ex?.GetBaseException();
            var text = full
                ? $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}"
                : $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}（同じエラーの {n} 回目） {b?.GetType().Name}: {b?.Message}{Environment.NewLine}";
            lock (LogGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(IgnoredLogPath)!);
                var fi = new FileInfo(IgnoredLogPath);
                if (fi.Exists && fi.Length > IgnoredMaxBytes)
                    File.Move(IgnoredLogPath, IgnoredLogPath + ".old", overwrite: true);
                File.AppendAllText(IgnoredLogPath, text);
            }
        }
        catch { }
    }

    private const long LogMaxBytes = 512 * 1024;

    /// <summary>
    /// ログファイルに追記する。512KB を超えたら「.old」に切り替える（古いほうは1つだけ残す）。
    /// ここで起きたエラーは無視する（記録の失敗で本来の処理を止めない）
    /// </summary>
    internal static void AppendLogLimited(string path, string text)
    {
        try
        {
            lock (LogGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > LogMaxBytes) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, text);
            }
        }
        catch { }
    }

    private static void EndNotify()
    {
        lock (Gate) { _notifying = false; _lastNotifiedUtc = DateTime.UtcNow; }
    }

    private static void ShowDialog(string where, Exception? ex, int others, bool repeatsLogged = false)
    {
        var msg = ex?.GetBaseException().Message ?? "不明なエラー";
        var extra = repeatsLogged
            ? "\r\n\r\n同じ原因のエラーは、これ以降は画面に出さず、ログにだけ記録します。"
              + (others > 0 ? $"\r\nこのほかに {others} 件のエラーをログに記録しました。" : "")
            : "";
        MessageBox.Show($"{where}\r\n\r\n{msg}{extra}\r\n\r\n詳細は次のファイルに保存しました:\r\n{LogPath}",
            "NetCompass", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    /// <summary>
    /// crash.log に追記する。同じ種類のエラーの2回目以降は、スタックトレースを省いて1行だけにする
    /// （1分ごとの処理が失敗し続けても、ログが大きくならないように）
    /// </summary>
    private static void WriteLog(string where, Exception? ex, int occurrence)
    {
        string text;
        if (occurrence <= 1)
            text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}\r\n{ex}\r\n\r\n";
        else
        {
            var b = ex?.GetBaseException();
            text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}（同じエラーの {occurrence} 回目）"
                   + $" {b?.GetType().Name}: {b?.Message}\r\n";
        }
        AppendLogLimited(LogPath, text);
    }

    /// <summary>エラーの種類を見分ける目印（元になった例外の型と、最初のスタックの行）</summary>
    private static string Signature(Exception? ex)
    {
        if (ex == null) return "?";
        var b = ex.GetBaseException();
        var st = b.StackTrace;
        var frame = "";
        if (!string.IsNullOrEmpty(st))
        {
            var i = st.IndexOf('\n');
            frame = (i < 0 ? st : st[..i]).Trim();
        }
        return $"{b.GetType().FullName}|{(frame.Length > 0 ? frame : b.Message)}";
    }
}
