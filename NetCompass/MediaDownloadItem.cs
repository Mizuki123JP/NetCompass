using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>メディアの取得に必要な、元のページの情報（Cookie・Referer・User-Agent）</summary>
internal sealed class MediaSource
{
    public required CoreWebView2 Core { get; init; }
    public required string Page { get; init; }
    public required string UserAgent { get; init; }
    public HttpClient Http { get; } = FastDownloadProbe.CreateClient(6);

    /// <summary>転送をたどりながら取りにいく（UI スレッドから呼ぶ）</summary>
    public async Task<HttpResponseMessage> GetAsync(string url, CancellationToken ct)
    {
        var cur = new Uri(url);
        for (int hop = 0; hop < 8; hop++)
        {
            if (cur.Scheme != Uri.UriSchemeHttp && cur.Scheme != Uri.UriSchemeHttps) throw new IOException("取得できないアドレスです");
            string referer = "";
            if (Uri.TryCreate(Page, UriKind.Absolute, out var p) && p.Scheme.StartsWith("http") && !(p.Scheme == "https" && cur.Scheme == "http"))
                referer = p.GetLeftPart(UriPartial.Authority) == cur.GetLeftPart(UriPartial.Authority)
                    ? p.GetLeftPart(UriPartial.Query) : p.GetLeftPart(UriPartial.Authority) + "/";
            string cookie = await FastDownloadProbe.CookieHeaderAsync(Core, cur);
            using var req = FastDownloadProbe.BuildRequest(cur.AbsoluteUri, UserAgent, referer, cookie);
            var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } loc)
            {
                cur = loc.IsAbsoluteUri ? loc : new Uri(cur, loc);
                resp.Dispose();
                continue;
            }
            return resp;
        }
        throw new IOException("転送が多すぎます");
    }

    public static byte[] DecodeData(string url)
    {
        int i = url.IndexOf(',');
        if (i < 0) throw new IOException("データを読み取れません");
        var body = url[(i + 1)..];
        return url[..i].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
            ? Convert.FromBase64String(Uri.UnescapeDataString(body))
            : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
    }
}

/// <summary>メディア一覧から保存する1件。ダウンロード画面に、他のダウンロードと並んで表示される</summary>
internal sealed class MediaDownloadItem : DownloadItem
{
    private static readonly SemaphoreSlim Slots = new(3);
    private readonly MediaSource _src;
    private readonly string _url, _work;
    private readonly CancellationTokenSource _cts = new();
    private string _final, _error = "";
    private int _state;   // 0=待機・受信中 1=完了 2=失敗 3=中止
    private bool _finishing;   // 受信が終わって、名前を戻している最中（この間は中止できない）
    private long _received, _total;
    private Task? _io;     // 作業用ファイルへの書き込み
    private Task? _move;   // 名前を戻す処理

    public MediaDownloadItem(MediaSource src, string url, string finalPath)
    {
        _src = src; _url = url; _final = finalPath; _work = finalPath + WorkExt;
        SourceUri = url.StartsWith("data:", StringComparison.Ordinal) ? "" : url;
    }

    public override string FilePath => _state == 1 ? _final : _work;
    public override string TargetPath => _final;
    public override string FileName => Path.GetFileName(_final);
    public override string From => SourceUri.Length > 0 ? UrlHelper.ToDisplay(SourceUri) : "ページ内のデータ";
    public override bool InProgress => _state == 0;
    public override bool IsCompleted => _state == 1;
    public override bool IsFinalizing => false;
    public override bool IsInterrupted => _state >= 2;
    public override bool IsPaused => false;
    public override bool IsResuming => false;
    public override bool CanPause => false;
    public override bool CanResume => false;
    public override bool CanCancel => _state == 0 && !_finishing;
    public override bool CanOpen => _state == 1;
    public override long BytesReceived => Interlocked.Read(ref _received);
    public override long TotalBytes => _total;
    public override bool Indeterminate => _state == 0 && _total <= 0;
    public override double Progress => _state == 1 ? 100 : _total > 0 ? Math.Min(100, BytesReceived * 100.0 / _total) : 0;
    public override string Status => _state switch
    {
        1 => "完了 - " + Size(BytesReceived),
        2 => "失敗しました（" + _error + "）",
        3 => "中止しました",
        _ => BytesReceived == 0 ? "待機中..." : Size(BytesReceived) + (_total > 0 ? " / " + Size(_total) : ""),
    };

    private static string Size(long b) => b < 1024 ? b + " B" : b < 1 << 20 ? $"{b / 1024.0:0.0} KB" : $"{b / 1048576.0:0.0} MB";

    public override void Pause() { }
    public override void Resume() { }
    public override void Cancel()
    {
        if (!CanCancel) return;
        _state = 3;
        _cts.Cancel();
        Refresh();
    }

    /// <summary>
    /// アプリの終了時に呼ぶ。受信中なら止めて、書きかけのファイルを消す。名前を戻している途中なら、終わるまで待つ（最長8秒）。
    /// UI スレッドを止めて待つので、ここで待つのは UI スレッドに戻らない処理（_io・_move）だけにする
    /// </summary>
    public void AbortForExit()
    {
        if (_state != 0) return;
        if (_finishing)
        {
            try { _move?.Wait(TimeSpan.FromSeconds(8)); } catch (Exception ex) { Program.LogIgnored("MediaDownloadItem.AbortForExit", ex); }
            return;
        }
        _state = 3;
        try { _cts.Cancel(); } catch (Exception ex) { Program.LogIgnored("MediaDownloadItem.AbortForExit", ex); }
        if (_io == null) return;   // まだファイルを作っていない
        try { _io.Wait(TimeSpan.FromSeconds(2)); } catch (Exception ex) { Program.LogIgnored("MediaDownloadItem.AbortForExit", ex); }
        try { File.Delete(_work); } catch (Exception ex) { Program.LogIgnored("MediaDownloadItem.AbortForExit", ex); }
    }

    public async Task RunAsync()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => Refresh();
        bool slot = false;
        try
        {
            await Slots.WaitAsync(_cts.Token);
            slot = true;
            timer.Start();
            string type = "";
            if (_url.StartsWith("data:", StringComparison.Ordinal))
            {
                var bytes = MediaSource.DecodeData(_url);
                _io = File.WriteAllBytesAsync(_work, bytes, _cts.Token);
                await _io;
                _received = _total = bytes.Length;
            }
            else
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                idle.CancelAfter(TimeSpan.FromSeconds(30));
                using var resp = await _src.GetAsync(_url, idle.Token);
                int code = (int)resp.StatusCode;
                if (code is 401 or 403) throw new IOException("アクセスが拒否されました");
                if (code != 200) throw new IOException("HTTP " + code);
                type = resp.Content.Headers.ContentType?.MediaType ?? "";
                if (type == "text/html" && !Path.GetExtension(_final).StartsWith(".htm", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("ファイルではなくWebページが返されました");
                _total = resp.Content.Headers.ContentLength ?? 0;
                _io = Task.Run(async () =>
                {
                    await using var input = await resp.Content.ReadAsStreamAsync(idle.Token);
                    await using var output = File.Create(_work);
                    var buf = new byte[81920];
                    int n;
                    while ((n = await input.ReadAsync(buf, idle.Token)) > 0)
                    {
                        idle.CancelAfter(TimeSpan.FromSeconds(30));
                        await output.WriteAsync(buf.AsMemory(0, n), idle.Token);
                        Interlocked.Add(ref _received, n);
                    }
                });
                await _io;
                if (_total > 0 && BytesReceived != _total) throw new IOException("接続が途中で切れました");
            }
            _cts.Token.ThrowIfCancellationRequested();
            await FinishAsync(type);
            _state = 1;
        }
        catch (Exception ex)
        {
            if (_state != 3)
            {
                _state = 2;
                _error = ex is IOException ? ex.Message : ex is OperationCanceledException ? "応答がありません" : "受信できませんでした";
                Program.LogIgnored("MediaDownloadItem.Run", ex);
            }
            try { File.Delete(_work); } catch (Exception ex2) { Program.LogIgnored("MediaDownloadItem.Delete", ex2); }
        }
        finally
        {
            timer.Stop();
            if (slot) Slots.Release();
            Refresh();
            OnChanged(nameof(FileName));
        }
    }

    /// <summary>
    /// 作業用の名前を戻す。同じ名前があれば番号を付け、上書きはしない。
    /// ウイルス対策ソフトなどがファイルを掴んでいて失敗することがあるので、少し待って何度かやり直す（標準のダウンロードと同じ）。
    /// どうしても戻せないときは、作業用の名前のまま残して「完了」にする（中身は完成しているので、消さない）。
    /// 名前の変更は別のスレッドで行うので、画面は止まらない
    /// </summary>
    private async Task FinishAsync(string mime)
    {
        _finishing = true;   // 戻している間に中止されると、状態とファイルが食い違うので、中止は受け付けない
        try
        {
            string ext = Path.GetExtension(_final);
            if (ext.Length == 0)
                ext = mime switch
                {
                    "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp", "image/gif" => ".gif",
                    "image/svg+xml" => ".svg", "image/avif" => ".avif", "video/mp4" => ".mp4", "video/webm" => ".webm",
                    "audio/mpeg" => ".mp3", "application/pdf" => ".pdf", "application/zip" => ".zip", _ => "",
                };
            string stem = Path.Combine(Path.GetDirectoryName(_final) ?? "", Path.GetFileNameWithoutExtension(_final));
            string work = _work;
            string zone = "[ZoneTransfer]\r\nZoneId=3\r\n" + (!IsStealth && SourceUri.Length > 0 ? "HostUrl=" + SourceUri + "\r\n" : "");

            var move = Task.Run<string?>(async () =>
            {
                for (int i = 0; i < 20; i++)
                {
                    if (!File.Exists(work)) throw new IOException("保存したファイルが見つかりません");
                    try
                    {
                        string dest = stem + ext;
                        for (int n = 2; File.Exists(dest); n++) dest = $"{stem} ({n}){ext}";   // 待っている間に同じ名前ができても、毎回選び直す
                        File.Move(work, dest);
                        try   // 標準のダウンロードと同じく「インターネットから入手」の印を付ける
                        {
                            File.WriteAllText(dest + ":Zone.Identifier", zone);
                        }
                        catch (Exception ex) { Program.LogIgnored("MediaDownloadItem.Motw", ex); }
                        return dest;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    await Task.Delay(300);
                }
                return null;
            });
            _move = move;
            string? moved = await move;

            _final = moved ?? _work;   // 戻せなかったときは、作業用の名前のまま
        }
        finally { _finishing = false; }
    }

    private void Refresh()
    {
        foreach (var n in new[] { nameof(Progress), nameof(Status), nameof(InProgress), nameof(IsCompleted),
                                  nameof(IsInterrupted), nameof(Indeterminate), nameof(CanCancel), nameof(CanOpen) })
            OnChanged(n);
    }
}
