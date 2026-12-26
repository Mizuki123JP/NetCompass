using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32.SafeHandles;

namespace NetCompass;

/// <summary>高速ダウンロードの事前調べの結果（この内容で、複数の接続に分けて受け取る）</summary>
public sealed class FastPlan
{
    public string Url = "";          // 転送先をたどった、実際の取得先
    public string SourceUrl = "";    // 転送をたどる前の URL（取得先の期限が切れたとき、ここからたどり直す）
    public string Referer = "";
    public string UserAgent = "";
    public string Cookie = "";       // 取得先に送る Cookie（ログイン中のサイトでも受け取れるように、ブラウザーのものを引き継ぐ）
    public long Total;
    public string ETag = "";         // 途中でファイルが差し替わっていないか確かめるために使う（If-Range）
    public string LastModified = "";
    public int Connections = 8;
    /// <summary>取得のたびに、その宛先の最新の Cookie をブラウザーから受け取る（UI スレッドで呼ぶこと。無ければ Cookie の控えを使う）</summary>
    public Func<Uri, Task<string>>? CookieProvider;
    /// <summary>取得できた Cookie の控え（元のタブが閉じられる・休止すると取り直せないため）</summary>
    public FastCookieCache Cookies = new();
}

/// <summary>
/// 宛先ごとの Cookie の控え。同じ宛先（パスまで）を優先し、無ければ同じオリジン（スキーム・ホスト・ポート）のものを使う。
/// 別のサイトや、https から http へは持ち出さない。メモリの中だけで持つ
/// </summary>
public sealed class FastCookieCache
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _map = new(StringComparer.Ordinal);

    public void Remember(Uri u, string cookie)
    {
        if (cookie.Length == 0) return;
        _map[u.GetLeftPart(UriPartial.Path)] = cookie;
        _map[u.GetLeftPart(UriPartial.Authority)] = cookie;
    }

    public string Recall(Uri u)
        => _map.TryGetValue(u.GetLeftPart(UriPartial.Path), out var c) || _map.TryGetValue(u.GetLeftPart(UriPartial.Authority), out c) ? c : "";
}

/// <summary>
/// 高速ダウンロードの入口。WebView2 の標準のダウンロードは1本の接続でしか受け取れないので、
/// 対応できるものだけ NetCompass 自身が複数の接続（Range リクエスト）に分けて同時に受け取る。
/// 対応できないとき（Range 非対応・サイズ不明・小さいファイルなど）は、従来どおり WebView2 のダウンロードを使う
/// </summary>
public static class FastDownloadProbe
{
    /// <summary>これより小さいファイルは、分けても速くならないので、標準のダウンロードにする</summary>
    public const long MinBytes = 4L * 1024 * 1024;

    /// <summary>サーバーが申告したサイズの上限（1 TiB）。これを超える申告は信用せず、標準のダウンロードにする（区間の管理や領域の確保が膨らむため）</summary>
    public const long MaxBytes = 1L << 40;

    /// <summary>高速ダウンロードを試す条件を満たしているか（設定がオン・http(s)・小さすぎない）</summary>
    public static bool Eligible(CoreWebView2DownloadOperation op, out string uri, out long total, out string mime)
    {
        uri = ""; total = 0; mime = "";
        try
        {
            if (!App.Settings.Data.FastDownload) return false;
            uri = op.Uri ?? "";
            if (!uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;   // blob: や data: は、ページの中にあるので取りにいけない
            if (PostRequestLog.WasPosted(uri)) return false;   // フォーム送信の結果は、GET で取り直さない
            total = (long)(op.TotalBytesToReceive ?? 0);
            mime = op.MimeType ?? "";
            // 大きさが分からないものは標準で受け取る。GET で取り直すと、別の内容（POST の結果でないもの）でも見分けられないため
            return total >= MinBytes;
        }
        catch (Exception ex) { Program.LogIgnored("FastDownloadProbe.Eligible", ex); return false; }
    }

    public static HttpClient CreateClient(int connections)
    {
        var h = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,                      // 転送は自分でたどる（転送先ごとに、その宛先の Cookie だけを送るため）
            AutomaticDecompression = DecompressionMethods.None,   // 圧縮されると Range の位置がずれるので、元のまま受け取る
            UseCookies = false,
            MaxConnectionsPerServer = Math.Max(connections + 1, 2),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        // プロキシは AppProxy（HttpClient.DefaultProxy）を使う。指定が無ければ Windows の設定
        return new HttpClient(h, true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// 送る Referer を、宛先ごとに決める（ブラウザーの標準 strict-origin-when-cross-origin と同じ）。
    /// 同じサイトにはページのアドレス、別のサイトにはサイト名まで、https から http へは何も送らない
    /// </summary>
    internal static string RefererFor(string referer, string url)
    {
        if (!Uri.TryCreate(referer, UriKind.Absolute, out var from) || !Uri.TryCreate(url, UriKind.Absolute, out var to)) return "";
        if (from.Scheme == Uri.UriSchemeHttps && to.Scheme != Uri.UriSchemeHttps) return "";
        bool same = from.Scheme == to.Scheme && from.Port == to.Port && string.Equals(from.Host, to.Host, StringComparison.OrdinalIgnoreCase);
        return same
            ? from.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped)
            : from.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + "/";
    }

    internal static HttpRequestMessage BuildRequest(string url, string ua, string referer, string cookie)
    {
        // HTTP/1.1 に固定する（HTTP/2 だと1本の接続に相乗りしてしまい、分けても速くならないため）
        var r = new HttpRequestMessage(HttpMethod.Get, url) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        if (ua.Length > 0) r.Headers.TryAddWithoutValidation("User-Agent", ua);
        referer = RefererFor(referer, url);
        if (referer.Length > 0) r.Headers.TryAddWithoutValidation("Referer", referer);
        if (cookie.Length > 0) r.Headers.TryAddWithoutValidation("Cookie", cookie);
        r.Headers.TryAddWithoutValidation("Accept", "*/*");
        r.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        return r;
    }

    internal static async Task<string> CookieHeaderAsync(CoreWebView2 core, Uri u)
    {
        try
        {
            var list = await core.CookieManager.GetCookiesAsync(u.AbsoluteUri);
            if (list == null || list.Count == 0) return "";
            return string.Join("; ", list.Select(c => c.Name + "=" + c.Value));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return ""; }   // 取得の前にタブが閉じられた
        catch (Exception ex) { Program.LogIgnored("FastDownloadProbe.Cookie", ex); return ""; }
    }

    /// <summary>
    /// 先頭の1バイトだけを Range で取りにいき、分けて受け取れるか調べる（UI スレッドから呼ぶ）。
    /// 分けられない・内容が WebView2 の見ているものと違うときは null（標準のダウンロードに任せる）
    /// </summary>
    public static async Task<FastPlan?> ProbeAsync(CoreWebView2 core, string uri, long knownTotal, string knownMime)
    {
        try
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var cur)) return null;
            string ua = "", referer = "";
            try { ua = core.Settings.UserAgent ?? ""; } catch (Exception ex) { Program.LogIgnored("FastDownloadProbe.UA", ex); }
            try
            {
                if (Uri.TryCreate(core.PageUrl(), UriKind.Absolute, out var src) && (src.Scheme == Uri.UriSchemeHttp || src.Scheme == Uri.UriSchemeHttps))
                    referer = src.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped);
            }
            catch (Exception ex) { Program.LogIgnored("FastDownloadProbe.Referer", ex); }

            int conns = Math.Clamp(App.Settings.Data.FastDownloadConnections, 2, 16);
            using var http = CreateClient(1);
            var cookies = new FastCookieCache();   // 転送の途中の宛先の分も控えておく
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            for (int hop = 0; hop < 8; hop++)
            {
                string cookie = await CookieHeaderAsync(core, cur);
                cookies.Remember(cur, cookie);
                using var req = BuildRequest(cur.AbsoluteUri, ua, referer, cookie);
                req.Headers.Range = new RangeHeaderValue(0, 0);
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                int code = (int)resp.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    var loc = resp.Headers.Location;
                    if (loc == null) return null;
                    cur = loc.IsAbsoluteUri ? loc : new Uri(cur, loc);
                    if (cur.Scheme != Uri.UriSchemeHttp && cur.Scheme != Uri.UriSchemeHttps) return null;
                    continue;
                }
                if (code != 206) return null;   // Range に対応していない（または認証が必要など）→ 標準のダウンロード
                var cr = resp.Content.Headers.ContentRange;
                if (cr == null || cr.Length == null || cr.From != 0) return null;
                long total = cr.Length.Value;
                if (total < MinBytes || total > MaxBytes) return null;
                if (knownTotal > 0 && knownTotal != total) return null;   // WebView2 が受け取ろうとしているものと大きさが違う
                var mt = resp.Content.Headers.ContentType?.MediaType ?? "";
                if (mt.Equals("text/html", StringComparison.OrdinalIgnoreCase) && !knownMime.Contains("html", StringComparison.OrdinalIgnoreCase))
                    return null;   // ファイルではなく、案内やログインのページが返ってきている
                // 1回限りの URL ではないことを、もう一度取りにいって確かめる（使えなければ、標準のダウンロードのまま）
                using (var again = BuildRequest(cur.AbsoluteUri, ua, referer, cookie))
                {
                    again.Headers.Range = new RangeHeaderValue(0, 0);
                    using var second = await http.SendAsync(again, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    if ((int)second.StatusCode != 206 || second.Content.Headers.ContentRange?.Length != total) return null;
                }
                var etag = resp.Headers.ETag;
                return new FastPlan
                {
                    Url = cur.AbsoluteUri,
                    SourceUrl = uri,
                    Referer = referer,
                    UserAgent = ua,
                    Cookie = cookie,
                    Total = total,
                    ETag = etag != null && !etag.IsWeak ? etag.ToString() : "",
                    LastModified = resp.Content.Headers.LastModified?.ToString("R") ?? "",
                    Connections = conns,
                    CookieProvider = u => CookieHeaderAsync(core, u),
                    Cookies = cookies,
                };
            }
            return null;
        }
        catch (Exception ex) { Program.LogIgnored("FastDownloadProbe.Probe", ex); return null; }
    }
}

/// <summary>サーバーが「混み合っている」「多すぎる」と答えたとき（接続の数を減らして、やり直す）</summary>
internal sealed class ThrottledException : Exception { }

/// <summary>
/// 複数の接続に分けて同時に受け取るダウンロード（Free Download Manager などと同じ、分割ダウンロード）。
/// ファイルを小さな区間に分け、複数の接続が空いた区間から順に取りにいく。一時停止しても、受け取った位置から続きを再開できる
/// </summary>
public sealed class FastDownloadItem : DownloadItem
{
    private const int StRunning = 0, StPaused = 1, StFinalizing = 2, StDone = 3, StFailed = 4, StCanceled = 5;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(5);

    private sealed class Chunk { public long Start; public long End; public long Pos; public bool Busy; }

    private readonly FastPlan _plan;
    private readonly string _workPath;
    private readonly bool _overwriteOk;
    private readonly Chunk[] _chunks;
    private readonly long _total;
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _timer;
    private readonly Queue<(DateTime At, long Bytes)> _samples = new();

    private string _finalPath;
    private int _st;                       // St プロパティ経由で読む
    private long _received;
    private CancellationTokenSource _cts = new();
    private Task _run = Task.CompletedTask;
    private HttpClient? _http;
    private int _maxActive;
    private Exception? _fatal;
    private string _failMessage = "";
    private double _speed;
    private bool _beginQueued;
    private volatile bool _motwFailed;   // 保存先が NTFS 以外などで、「インターネットから入手」の印を付けられなかった

    private int St => Volatile.Read(ref _st);

    public FastDownloadItem(FastPlan plan, string finalPath, string sourceUri)
    {
        _plan = plan;
        _finalPath = finalPath;
        _workPath = finalPath + WorkExt;
        _total = Math.Clamp(plan.Total, 1L, FastDownloadProbe.MaxBytes);   // Probe でも弾くが、ここでも上限を守る
        _maxActive = plan.Connections;
        SourceUri = sourceUri ?? "";
        try { _overwriteOk = File.Exists(finalPath); }
        catch (Exception ex) { Program.LogIgnored("FastDownloadItem.OverwriteCheck", ex); }
        _ui = System.Windows.Application.Current.Dispatcher;

        // 区間の大きさ：接続の数の4倍くらいに分ける（1〜16 MB）。終わりごろに接続が遊ばないように、細かめにする
        long size = Math.Clamp(_total / (plan.Connections * 4L), 1L << 20, 16L << 20);
        int count = (int)((_total + size - 1) / size);
        _chunks = new Chunk[count];
        for (int i = 0; i < count; i++)
        {
            long s = i * size;
            _chunks[i] = new Chunk { Start = s, End = Math.Min(s + size, _total) - 1, Pos = s };
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>受け取りを始める（一覧に加えたあとで呼ぶ）</summary>
    public void Start()
    {
        try
        {
            var dir = Path.GetDirectoryName(_workPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // 確保する前に空き容量を確かめる（足りないのに、FAT やネットワーク上で全体を確保してしまわないように）
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(_workPath));
                if (!string.IsNullOrEmpty(root) && new DriveInfo(root).AvailableFreeSpace < _total)
                {
                    Fail("保存先の空き容量が足りません");
                    return;
                }
            }
            catch (Exception ex) { Program.LogIgnored("FastDownloadItem.FreeSpace", ex); }   // UNC パスなどで調べられないときは、そのまま進める
            using var fs = new FileStream(_workPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            fs.SetLength(_total);   // 先に全体の大きさを確保して、各区間を決まった位置に書けるようにする
        }
        catch (Exception ex)
        {
            Program.LogIgnored("FastDownloadItem.Allocate", ex);
            Fail("保存先に書き込めません");
            return;
        }
        _timer.Start();
        BeginRun();
    }

    // ───────── 一覧に出す情報 ─────────

    public override string FilePath => St == StDone && !_renameFailed ? _finalPath : _workPath;
    private volatile bool _renameFailed;
    public override string TargetPath => _finalPath;
    public override string FileName => Path.GetFileName(_finalPath);
    public override string From => UrlHelper.ToDisplay(SourceUri);
    public override bool InProgress => St is StRunning or StPaused;
    public override bool IsCompleted => St == StDone;
    public override bool IsFinalizing => St == StFinalizing;
    public override bool IsInterrupted => St is StFailed or StCanceled;
    public override bool IsPaused => St == StPaused;
    public override bool IsResuming => false;
    public override bool CanPause => St == StRunning;
    public override bool CanResume => St == StPaused || (_renameFailed && St == StDone);
    public override bool CanCancel => St is StRunning or StPaused;
    public override bool CanOpen => St == StDone && !_renameFailed;
    public override long BytesReceived => Interlocked.Read(ref _received);
    public override long TotalBytes => _total;
    public override bool Indeterminate => false;
    public override double Progress => St == StDone ? 100 : _total > 0 ? Math.Min(100.0, BytesReceived * 100.0 / _total) : 0;

    public override string Status
    {
        get
        {
            if (_renameFailed && St == StDone) return "名前を戻せませんでした（「再開」でやり直せます）";
            long rec = BytesReceived;
            switch (St)
            {
                case StFinalizing: return "仕上げています...";
                case StDone:
                    return "完了 - " + Fmt(_total)
                        + (_motwFailed ? "（この保存先では「ネットから入手」の印を付けられませんでした。開く前にご注意ください）" : "");
                case StPaused:
                    return _failMessage.Length > 0
                        ? $"中断しました（{_failMessage}）「再開」で続けられます - {Fmt(rec)}"
                        : "一時停止中 - " + Fmt(rec);
                case StCanceled: return "中止しました";
                case StFailed: return "失敗しました" + (_failMessage.Length > 0 ? "（" + _failMessage + "）" : "");
                default: return $"{Fmt(rec)} / {Fmt(_total)}" + SpeedText(rec) + $" - {Math.Max(_maxActive, 1)}接続";
            }
        }
    }

    // ───────── 操作 ─────────

    public override void Pause()
    {
        if (!CanPause) return;
        Volatile.Write(ref _st, StPaused);
        try { _cts.Cancel(); } catch (Exception ex) { Program.LogIgnored("FastDownloadItem.Pause", ex); }
        ResetSpeed();
        Refresh();
    }

    public override void Resume()
    {
        if (!CanResume) return;
        if (_renameFailed)
        {
            _renameFailed = false;
            Volatile.Write(ref _st, StRunning);
            BeginFinalize();
            return;
        }
        _failMessage = "";
        Volatile.Write(ref _st, StRunning);
        ResetSpeed();
        Refresh();
        if (_beginQueued) return;   // すでに再開待ち（その中で続きから始まる）
        _beginQueued = true;
        var prev = _run;            // 止めた接続が片付くのを待ってから、続きを始める
        _ = Task.Run(async () =>
        {
            try { await prev.ConfigureAwait(false); } catch (Exception ex) { Program.LogIgnored("FastDownloadItem.ResumeWait", ex); }
            _ = _ui.BeginInvoke(new Action(() => { _beginQueued = false; BeginRun(); }));
        });
    }

    /// <summary>
    /// アプリの終了時に呼ぶ。受信中・一時停止中の分を止めて、作業用ファイル（確保済みの大きなファイル）を消す。
    /// 次回の起動で続きを再開する仕組みは無いので、残しても容量を使うだけになる。止めた接続は、少し（2秒まで）だけ待つ
    /// </summary>
    public void AbortForExit()
    {
        // 仕上げ中は中止せず、名前を戻して「ネットから入手」の印を付け終えるまで待つ（最長8秒）
        for (int i = 0; i < 160 && St == StFinalizing; i++) Thread.Sleep(50);
        if (!(St is StRunning or StPaused)) return;
        Volatile.Write(ref _st, StCanceled);
        try { _cts.Cancel(); } catch (Exception ex) { Program.LogIgnored("FastDownloadItem.AbortForExit", ex); }
        try { _run.Wait(TimeSpan.FromSeconds(2)); } catch (Exception ex) { Program.LogIgnored("FastDownloadItem.AbortForExit", ex); }
        DeleteWork();
        DisposeHttp();
    }

    public override void Cancel()
    {
        if (!CanCancel) return;
        Volatile.Write(ref _st, StCanceled);
        try { _cts.Cancel(); } catch (Exception ex) { Program.LogIgnored("FastDownloadItem.Cancel", ex); }
        Refresh();
        var prev = _run;
        _ = Task.Run(async () =>
        {
            try { await prev.ConfigureAwait(false); } catch (Exception ex) { Program.LogIgnored("FastDownloadItem.CancelWait", ex); }
            DeleteWork();
            DisposeHttp();
        });
    }

    // ───────── 受け取り ─────────

    private void BeginRun()
    {
        if (St != StRunning) return;   // 再開待ちの間に、一時停止・中止された
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _http ??= FastDownloadProbe.CreateClient(_plan.Connections);
        ResetSpeed();
        _run = Task.Run(() => RunAsync(ct));
        if (!_timer.IsEnabled) _timer.Start();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        SafeFileHandle? fh = null;
        using var link = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            fh = File.OpenHandle(_workPath, FileMode.Open, FileAccess.Write, FileShare.Read, FileOptions.Asynchronous);
            _maxActive = _plan.Connections;
            _fatal = null;
            // 終盤に、最後の区間を持った接続が「混んでいる」と断られて抜けると、ほかの接続はすでに終わっていて取り残される。
            // 取り残しがあれば、残った区間だけ、もう一度接続を立ち上げて受け取る（数回まで）
            for (int round = 0; round < 5; round++)
            {
                var tasks = new Task[_plan.Connections];
                for (int i = 0; i < tasks.Length; i++) { int idx = i; tasks[i] = Task.Run(() => WorkerAsync(idx, fh, link)); }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                if (_fatal != null || link.IsCancellationRequested || _chunks.All(c => c.Pos > c.End)) break;
            }
        }
        catch (Exception ex) { _fatal ??= ex; }
        finally { fh?.Dispose(); }

        if (ct.IsCancellationRequested) return;   // 一時停止・中止は、操作した側が後始末をする
        if (_fatal != null)
        {
            if (CanRetryLater(_fatal)) Interrupt(Describe(_fatal));
            else Fail(Describe(_fatal));
            return;
        }
        if (!_chunks.All(c => c.Pos > c.End)) { Interrupt("最後まで届きませんでした"); return; }
        BeginFinalize();
    }

    private Chunk? Claim()
    {
        lock (_chunks)
        {
            foreach (var c in _chunks)
                if (!c.Busy && c.Pos <= c.End) { c.Busy = true; return c; }
        }
        return null;
    }

    private void Release(Chunk c) { lock (_chunks) c.Busy = false; }

    private async Task WorkerAsync(int idx, SafeFileHandle fh, CancellationTokenSource link)
    {
        var ct = link.Token;
        var buf = ArrayPool<byte>.Shared.Rent(128 * 1024);
        Chunk? c = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (idx >= Volatile.Read(ref _maxActive)) return;   // サーバーに断られて、接続を減らした
                c = Claim();
                if (c == null) return;
                int fails = 0;
                while (true)
                {
                    long before = c.Pos;
                    try { await DownloadChunkAsync(c, fh, buf, ct).ConfigureAwait(false); break; }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex) when (ex is ThrottledException or OperationCanceledException or IOException or HttpRequestException)
                    {
                        if (c.Pos > before) fails = 0;   // 少しでも受け取れて前に進んだら、数え直す
                        if (++fails > 6) throw;   // 進まないまま何度やり直してもだめなら、あきらめる
                        if (ex is ThrottledException)
                        {
                            int cur = Volatile.Read(ref _maxActive);
                            if (cur > 1) Volatile.Write(ref _maxActive, cur - 1);   // 混んでいるサーバーには、接続を1本ずつ減らす
                        }
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(fails * 1.5, 8)), ct).ConfigureAwait(false);
                        if (idx >= Volatile.Read(ref _maxActive)) break;
                    }
                }
                Release(c);
                c = null;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _fatal ??= ex;
            try { link.Cancel(); } catch (Exception ex2) { Program.LogIgnored("FastDownloadItem.WorkerCancel", ex2); }
        }
        finally
        {
            if (c != null) Release(c);
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    /// <summary>
    /// 区間の要求を送る。転送（301/302/303/307/308）は自分でたどる（区間ごとに転送する CDN・署名付きURLでも受け取れるように）。
    /// Cookie は、宛先ごとにブラウザーから取り直す（長いダウンロードの途中でセッションが更新されても、宛先が変わっても、別のサイトに Cookie を送らない）
    /// </summary>
    private async Task<HttpResponseMessage> SendRangeAsync(HttpClient http, Chunk c, CancellationToken ct)
    {
        var url = _plan.Url;
        var (resp, final) = await FollowRangeAsync(http, url, c, ct).ConfigureAwait(false);
        if (!IsExpired((int)resp.StatusCode) || _plan.SourceUrl.Length == 0 || _plan.SourceUrl == url) return resp;

        // 署名付き URL などは期限が切れるので、最初の URL から転送をたどり直して、新しい取得先をもらう
        try
        {
            var (fresh, freshUrl) = await FollowRangeAsync(http, _plan.SourceUrl, c, ct).ConfigureAwait(false);
            // 同じファイルの続きが返ってきたときだけ、取得先を入れ替える（案内のページなどは使わない）
            if ((int)fresh.StatusCode == 206 && fresh.Content.Headers.ContentRange?.Length == _total)
            {
                _plan.Url = freshUrl.AbsoluteUri;
                resp.Dispose();
                return fresh;
            }
            fresh.Dispose();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException) { Program.LogIgnored("FastDownloadItem.Refresh", ex); }
        return resp;   // 取り直せないときは、元の応答のまま返す（受信済みの分を残して中断になる）
    }

    private static bool IsExpired(int code) => code is 401 or 403 or 410;

    private async Task<(HttpResponseMessage, Uri)> FollowRangeAsync(HttpClient http, string url, Chunk c, CancellationToken ct)
    {
        var cur = new Uri(url);
        for (int hop = 0; hop < 6; hop++)
        {
            string cookie = await FreshCookieAsync(cur, ct).ConfigureAwait(false);
            using var req = FastDownloadProbe.BuildRequest(cur.AbsoluteUri, _plan.UserAgent, _plan.Referer, cookie);
            req.Headers.Range = new RangeHeaderValue(c.Pos, c.End);
            if (_plan.ETag.Length > 0) req.Headers.TryAddWithoutValidation("If-Range", _plan.ETag);
            else if (_plan.LastModified.Length > 0) req.Headers.TryAddWithoutValidation("If-Range", _plan.LastModified);

            var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is not (301 or 302 or 303 or 307 or 308)) return (resp, cur);

            var loc = resp.Headers.Location;
            resp.Dispose();
            if (loc == null) throw new IOException("転送先が分かりません");
            var next = loc.IsAbsoluteUri ? loc : new Uri(cur, loc);
            if (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps) throw new IOException("転送先が使えません");
            cur = next;
        }
        throw new IOException("転送が多すぎます");
    }

    /// <summary>その宛先の最新の Cookie。取れなかった（タブが閉じられたなど）ときは、その宛先の控えを使う</summary>
    private async Task<string> FreshCookieAsync(Uri u, CancellationToken ct)
    {
        var provider = _plan.CookieProvider;
        if (provider != null)
        {
            try
            {
                var fresh = await _ui.InvokeAsync(() => provider(u)).Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(fresh)) { _plan.Cookies.Remember(u, fresh); return fresh; }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Program.LogIgnored("FastDownloadItem.FreshCookie", ex); }
        }
        return _plan.Cookies.Recall(u);
    }

    /// <summary>1つの区間を、いまの位置から最後まで受け取ってファイルに書く</summary>
    private async Task DownloadChunkAsync(Chunk c, SafeFileHandle fh, byte[] buf, CancellationToken ct)
    {
        var http = _http ?? throw new OperationCanceledException();
        using var rto = CancellationTokenSource.CreateLinkedTokenSource(ct);
        rto.CancelAfter(IdleTimeout);   // データが一定時間まったく来ないときは、つなぎ直す
        using var resp = await SendRangeAsync(http, c, rto.Token).ConfigureAwait(false);
        int code = (int)resp.StatusCode;
        if (code == 429 || code == 503) throw new ThrottledException();
        if (code != 206) throw new IOException("HTTP " + code);
        if (resp.Content.Headers.ContentRange?.From != c.Pos) throw new IOException("サーバーの応答が想定と違います");
        // 全体の大きさが変わっていたら、途中でファイルが差し替わっている（新旧が混ざらないように止める）
        if (resp.Content.Headers.ContentRange.Length is long all && all != _total) throw new IOException("途中でファイルが変わりました");

        await using var stream = await resp.Content.ReadAsStreamAsync(rto.Token).ConfigureAwait(false);
        while (c.Pos <= c.End)
        {
            rto.CancelAfter(IdleTimeout);
            int want = (int)Math.Min(buf.Length, c.End - c.Pos + 1);
            int n = await stream.ReadAsync(buf.AsMemory(0, want), rto.Token).ConfigureAwait(false);
            if (n <= 0) break;
            await RandomAccess.WriteAsync(fh, buf.AsMemory(0, n), c.Pos, ct).ConfigureAwait(false);
            c.Pos += n;
            Interlocked.Add(ref _received, n);
        }
        if (c.Pos <= c.End) throw new IOException("接続が途中で切れました");
    }

    private static string Describe(Exception ex) => ex switch
    {
        ThrottledException => "サーバーが接続を制限しています",
        HttpRequestException => "サーバーに接続できません",
        IOException io => io.Message.Length <= 40 ? io.Message : io.Message[..40],
        _ => "受信できませんでした",
    };

    /// <summary>混雑や通信の切断など、時間をおけば続きから受け取れる見込みのある失敗か（保存先の問題・ファイルの差し替わりは含めない）</summary>
    private static bool CanRetryLater(Exception ex) => ex switch
    {
        ThrottledException or HttpRequestException or HttpIOException or OperationCanceledException => true,
        IOException io => io.InnerException is System.Net.Sockets.SocketException
            || io.Message == "接続が途中で切れました" || io.Message.StartsWith("HTTP 5")
            || io.Message is "HTTP 401" or "HTTP 403" or "HTTP 410",   // 期限切れ・ログイン切れは、受信済みの分を消さない
        _ => false,
    };

    /// <summary>受信済みの分を残して一時停止にする（「再開」で続きから受け取れる）</summary>
    private void Interrupt(string message)
    {
        _failMessage = message;   // 一時停止の表示に理由を出すため、状態を変える前に入れる
        if (Interlocked.CompareExchange(ref _st, StPaused, StRunning) != StRunning) return;
        _ui.BeginInvoke(new Action(() => { ResetSpeed(); Refresh(); }));
    }

    private void Fail(string message)
    {
        if (Interlocked.CompareExchange(ref _st, StFailed, StRunning) != StRunning) return;
        _failMessage = message;
        DeleteWork();
        DisposeHttp();
        _ui.BeginInvoke(new Action(Refresh));
    }

    // ───────── 仕上げ ─────────

    /// <summary>受信が終わったら、作業用ファイル（名前.ncdownload）を本来の名前に戻す（ウイルス対策ソフトなどが掴んでいても、少し待ってやり直す）</summary>
    private void BeginFinalize()
    {
        if (Interlocked.CompareExchange(ref _st, StFinalizing, StRunning) != StRunning) return;
        _ui.BeginInvoke(new Action(Refresh));
        _ = Task.Run(async () =>
        {
            string result = _workPath;   // 戻せなかったときは、作業用の名前のまま（中身は完成している）
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    try
                    {
                        if (!File.Exists(_workPath)) break;   // 消された。同じ名前の古いファイルを、完成品とはみなさない
                        var dest = _finalPath;
                        if (File.Exists(dest) && !_overwriteOk) dest = UniqueBeside(dest);
                        File.Move(_workPath, dest, _overwriteOk);
                        result = dest;
                        break;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    await Task.Delay(300).ConfigureAwait(false);
                }
                if (!string.Equals(result, _workPath, StringComparison.OrdinalIgnoreCase))
                    _motwFailed = !await WriteMotwAsync(result).ConfigureAwait(false);
            }
            catch (Exception ex) { Program.LogIgnored("FastDownloadItem.Finalize", ex); }
            if (string.Equals(result, _workPath, StringComparison.OrdinalIgnoreCase) && !File.Exists(_workPath))
            {
                _failMessage = "作業用ファイルがなくなりました";
                Volatile.Write(ref _st, StFailed);
                DisposeHttp();
                _ = _ui.BeginInvoke(new Action(Refresh));
                return;
            }
            _renameFailed = string.Equals(result, _workPath, StringComparison.OrdinalIgnoreCase) && File.Exists(_workPath);
            if (!_renameFailed) _finalPath = result;
            Volatile.Write(ref _st, StDone);
            DisposeHttp();
            _ = _ui.BeginInvoke(new Action(() => { Refresh(); OnChanged(nameof(FileName)); }));
        });
    }

    /// <summary>「インターネットから入手したファイル」の印（Zone.Identifier）を付ける。標準のダウンロードと同じく、開くときの警告（SmartScreen など）が働くようにする</summary>
    private async Task<bool> WriteMotwAsync(string path)
    {
        // ウイルス対策ソフトが掴んでいる間は書けないことがあるので、少し待って数回やり直す
        for (int i = 0; i < 4; i++)
        {
            if (WriteMotw(path)) return true;
            await Task.Delay(300).ConfigureAwait(false);
        }
        return false;
    }

    private bool WriteMotw(string path)
    {
        try
        {
            var sb = new StringBuilder("[ZoneTransfer]\r\nZoneId=3\r\n");
            if (!IsStealth)   // Stealth では、どこから取ったかをファイルに残さない
            {
                if (_plan.Referer.Length > 0) sb.Append("ReferrerUrl=").Append(_plan.Referer).Append("\r\n");
                if (SourceUri.Length > 0) sb.Append("HostUrl=").Append(SourceUri).Append("\r\n");
            }
            File.WriteAllText(path + ":Zone.Identifier", sb.ToString());
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("FastDownloadItem.Motw", ex); return false; }
    }

    private static string UniqueBeside(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; i < 1000; i++)
        {
            var c = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(c) && !File.Exists(c + WorkExt)) return c;
        }
        return path;
    }

    private void DeleteWork()
    {
        for (int i = 0; i < 5; i++)
        {
            try { if (File.Exists(_workPath)) File.Delete(_workPath); return; }
            catch (Exception ex) { Program.LogIgnored("FastDownloadItem.DeleteWork", ex); Thread.Sleep(200); }
        }
    }

    private void DisposeHttp()
    {
        try { Interlocked.Exchange(ref _http, null)?.Dispose(); }
        catch (Exception ex) { Program.LogIgnored("FastDownloadItem.Dispose", ex); }
    }

    // ───────── 画面の更新 ─────────

    private void Tick()
    {
        if (St == StRunning) UpdateSpeed(BytesReceived);
        Refresh();
        if (St is StDone or StFailed or StCanceled) _timer.Stop();
    }

    private void UpdateSpeed(long bytes)
    {
        var now = DateTime.UtcNow;
        _samples.Enqueue((now, bytes));
        while (_samples.Count > 1 && now - _samples.Peek().At > SpeedWindow) _samples.Dequeue();
        var first = _samples.Peek();
        var seconds = (now - first.At).TotalSeconds;
        _speed = seconds >= 1.0 && bytes >= first.Bytes ? (bytes - first.Bytes) / seconds : 0;   // 測り始めて1秒たつまでは出さない
    }

    private void ResetSpeed() { _samples.Clear(); _speed = 0; }

    private string SpeedText(long rec)
    {
        if (_speed <= 0) return "";
        var text = " - " + Fmt((long)_speed) + "/s";
        long remain = _total - rec;
        if (remain > 0) text += " - 残り 約" + Dur(remain / _speed);
        return text;
    }

    private static string Dur(double seconds)
    {
        long s = (long)Math.Ceiling(Math.Max(seconds, 1));
        if (s < 60) return s + "秒";
        if (s < 3600) return $"{s / 60}分{s % 60:00}秒";
        if (s < 100 * 3600) return $"{s / 3600}時間{s % 3600 / 60}分";
        return "100時間以上";
    }

    private static string Fmt(long bytes)
    {
        double b = bytes;
        string[] u = { "B", "KB", "MB", "GB" };
        int i = 0;
        while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
        return i == 0 ? $"{b:0} {u[i]}" : $"{b:0.0} {u[i]}";
    }

    private void Refresh()
    {
        foreach (var n in new[] { nameof(Progress), nameof(Status), nameof(InProgress), nameof(IsCompleted), nameof(IsFinalizing),
                                  nameof(IsInterrupted), nameof(Indeterminate), nameof(CanCancel), nameof(CanOpen), nameof(IsPaused),
                                  nameof(IsResuming), nameof(CanPause), nameof(CanResume) })
            OnChanged(n);
    }
}
