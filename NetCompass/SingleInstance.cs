using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace NetCompass;

/// <summary>
/// 1つのプロセスだけで動かす仕組み。2つ目を起動したときは、開きたいURLを最初のプロセスに渡して終了する
/// （他のアプリのリンクや .html のダブルクリックを、いま動いている NetCompass のタブで開くため）
/// </summary>
public static class SingleInstance
{
    private static readonly string PipeName = "NetCompass.Pipe." + Environment.UserName + "." + System.Diagnostics.Process.GetCurrentProcess().SessionId;   // ミューテックス（Local\\）と同じく、セッションごとに分ける
    private static Mutex? _mutex;
    private const int ConnectTimeoutMs = 2000;   // 1回あたりの接続待ち（2回試すので、最長でも約4秒で見切る）
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(3);   // 相手が送り終えて閉じるまで待つ最長の時間
    private const int MaxReceivedItems = 100;

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int dwProcessId);

    /// <summary>最初のプロセスなら true。false のときは、すでに別の NetCompass が動いている</summary>
    public static bool TryBecomePrimary()
    {
        try
        {
            _mutex = new Mutex(true, @"Local\NetCompass.SingleInstance", out bool created);
            return created;
        }
        catch (Exception ignoredEx1)
        {
            // ミューテックスを作れなかったときは、受け付けのパイプにつながるかで、別の NetCompass が動いているかを確かめる。
            // つながるのに「最初のプロセス」として起動すると、2つが同じデータファイルへ書き込んでしまう。
            // つながらなければ（動いているものが無い、または判定できない）、普通に起動する
            Program.LogIgnored("SingleInstance.TryBecomePrimary", ignoredEx1);
            return !PrimaryPipeExists();
        }
    }

    /// <summary>受け付けのパイプに短時間でつながるか（つながれば、別の NetCompass が動いている）。つないだらすぐ閉じる（相手には空の合図として届く）</summary>
    private static bool PrimaryPipeExists()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(500);
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("SingleInstance.PrimaryPipeExists", ex); return false; }
    }

    /// <summary>
    /// 動いている NetCompass に、開きたいURLを渡す（空でも渡す＝ウィンドウを前に出してもらう）。
    /// 起動した直後で、まだ受け付けを始めていないこともあるので、2回まで試す
    /// </summary>
    public static bool SendToPrimary(IEnumerable<string> targets)
    {
        var list = targets.Select(t => t.Replace("\r", "").Replace("\n", "")).ToList();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                AllowSetForegroundWindow(-1);   // 受け取った側が、ウィンドウを前に出せるようにする
                // CurrentUserOnly：同じユーザーが作ったパイプにだけつなぐ（他のユーザーに同じ名前を先に作られて、URLを横取りされないように）
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                client.Connect(ConnectTimeoutMs);
                using var w = new StreamWriter(client, new UTF8Encoding(false));
                foreach (var t in list) w.WriteLine(t);
                w.Flush();
                return true;
            }
            catch (Exception ignoredEx2) { Program.LogIgnored("SingleInstance.SendToPrimary", ignoredEx2); }
        }
        return false;
    }

    /// <summary>
    /// 2つ目のプロセスから届くURLの受け付けを始める（バックグラウンドで待つ。届いたら onReceived を呼ぶ）。
    /// つないだまま送らない・閉じない相手がいても止まらないよう、読み込みには時間の上限を付ける
    /// （上限を過ぎたら、そこまでに届いた分で進め、その接続は切って次を待つ）
    /// </summary>
    public static void StartServer(Action<List<string>> onReceived)
    {
        _ = Task.Run(async () =>
        {
            int failDelay = 200;   // 作れない状態が続くとき（名前を先に取られているなど）は、間隔を延ばして負荷をかけない
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    failDelay = 200;
                    await server.WaitForConnectionAsync();
                    using var cts = new CancellationTokenSource(ReceiveTimeout);
                    using var r = new StreamReader(server, Encoding.UTF8);
                    var list = new List<string>();
                    bool complete = false;
                    try
                    {
                        string? line;
                        while ((line = await r.ReadLineAsync(cts.Token)) != null)
                            if (line.Length > 0 && list.Count < MaxReceivedItems) list.Add(line);
                        complete = true;
                    }
                    catch (OperationCanceledException) { }   // 相手が閉じなかった
                    // 最後まで受け取れたとき（空でも「前に出して」の合図）か、途中まででも届いたものがあるときだけ進める
                    if (complete || list.Count > 0) onReceived(list);
                }
                catch (Exception ignoredEx3) { Program.LogIgnored("SingleInstance.StartServer", ignoredEx3); await Task.Delay(failDelay); failDelay = Math.Min(failDelay * 2, 5000); }
            }
        });
    }
}
