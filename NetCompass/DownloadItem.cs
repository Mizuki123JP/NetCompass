using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>ダウンロード1件分の情報（ダウンロード画面の1行）</summary>
public class WebViewDownloadItem : DownloadItem
{
    public CoreWebView2DownloadOperation Op { get; }

    private readonly DispatcherTimer _timer;
    private bool _dirty;
    private bool _cancelRequested;
    // WebView2 の利用バージョンには IsPaused プロパティがないため、Pause/Resume の呼び出し状態を保持する
    private bool _paused;
    // 再開を要求してから、状態が進行中に戻るまでの間（この間の Interrupted は失敗とみなさない）
    private bool _resuming;
    // 一度でも一時停止したダウンロードは、ファイルの有無から完了とみなさない（途中のファイルを完成品と取り違えるため）
    private bool _everPaused;
    private DateTime _resumeAtUtc;

    // WebView2 を破棄したり、通知が届かなくなったりしても進捗が止まって見えないよう、
    // 通知（イベント）だけに頼らず、タイマーごとに値を読み直す。読めないときは最後に読めた値を使う
    private CoreWebView2DownloadState _state = CoreWebView2DownloadState.InProgress;
    private long _bytes;
    private long _total;
    private string _filePath = "";
    private long _lastBytes = -1;
    private DateTime _lastChangeUtc = DateTime.UtcNow;
    private bool _assumedDone;       // 通知は止まったが、ファイルが出来上がっているので完了とみなす
    // ダウンロードの速さ（直近の数秒の平均。一時停止中・再開待ちは測らない）
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(5);
    private readonly Queue<(DateTime At, long Bytes)> _samples = new();
    private double _speed;           // バイト/秒（まだ測れない・止まっているときは 0）
    private string _speedText = "";
    private long _assumedSize;

    // 本来の保存先（完了後の名前）。空なら、作業用ファイルを使わない（従来どおり、WebView2 が決めた場所にそのまま書く）
    private string _finalPath = "";
    private bool _finalized;          // 作業用ファイルを本来の名前に戻した（戻せなかったときも、結論が出たら true）
    private bool _finalizing;         // 名前を戻している最中
    private readonly bool _overwriteOk;   // 開始時にすでに同じ名前のファイルがあった（保存先の確認で、上書きを選んだ場合など）

    public WebViewDownloadItem(CoreWebView2DownloadOperation op, string finalPath = "")
    {
        Op = op;
        _finalPath = finalPath ?? "";
        _finalized = _finalPath.Length == 0;
        try { _overwriteOk = _finalPath.Length > 0 && File.Exists(_finalPath); }
        catch (Exception ex) { Program.LogIgnored("DownloadItem.OverwriteCheck", ex); }
        try { SourceUri = op.Uri ?? ""; }
        catch (Exception ignoredEx8) { Program.LogIgnored("DownloadItem.SourceUri", ignoredEx8); SourceUri = ""; }

        // 進捗の通知は非常に頻繁に来るので、画面の更新は一定間隔にまとめる（画面が固まらないように）
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Poll();
        _timer.Start();

        op.BytesReceivedChanged += (_, _) => _dirty = true;
        op.StateChanged += (_, _) =>
        {
            _dirty = false;
            SyncPauseState();
            Refresh();
            if (StateNow == CoreWebView2DownloadState.Completed) BeginFinalize();
            if (!InProgress) _timer.Stop();
            else if (!_timer.IsEnabled) _timer.Start();   // 遅れて再開できたときも、進捗の更新を続ける
        };
    }

    /// <summary>いま実際にファイルがある場所。ダウンロード中は作業用ファイル（.ncdownload）、完了後は本来の名前</summary>
    public override string FilePath
    {
        get
        {
            if (_finalPath.Length > 0 && _finalized && !_renameFailed) return _finalPath;
            try { var p = Op.ResultFilePath; if (!string.IsNullOrEmpty(p)) _filePath = p; }
            catch (Exception ignoredEx2) { Program.LogIgnored("DownloadItem.FilePath", ignoredEx2); }
            return _filePath;
        }
    }
    /// <summary>完了後の保存先（作業用ファイルを使わないときは、FilePath と同じ）。同じ名前の取り合いを避けるために使う</summary>
    public override string TargetPath => _finalPath.Length > 0 ? _finalPath : FilePath;
    /// <summary>一覧に出す名前（ダウンロード中も、拡張子 .ncdownload は付けない）</summary>
    public override string FileName => Path.GetFileName(TargetPath);
    public override string From => UrlHelper.ToDisplay(SourceUri);

    private CoreWebView2DownloadState StateNow
    {
        get
        {
            try { _state = Op.State; } catch (Exception ignoredEx3) { Program.LogIgnored("DownloadItem.State", ignoredEx3); }
            return _state;
        }
    }
    private long BytesNow
    {
        get
        {
            try { _bytes = Op.BytesReceived; } catch (Exception ignoredEx4) { Program.LogIgnored("DownloadItem.BytesReceived", ignoredEx4); }
            return _bytes;
        }
    }

    // WebView2 は、一時停止中のダウンロードを「Interrupted（中断）」として返す。
    // 自分で一時停止した（_paused）ものは、失敗ではなく「一時停止中」として扱う
    public override bool InProgress => !_assumedDone && (StateNow == CoreWebView2DownloadState.InProgress || IsPaused || IsResuming);
    // 受信は終わっても、作業用ファイルを本来の名前に戻すまでは「完了」にしない（開く・フォルダーを開く、が空振りしないように）
    public override bool IsCompleted => (_assumedDone || StateNow == CoreWebView2DownloadState.Completed) && _finalized && !_workLost;
    /// <summary>受信は終わり、本来の名前に戻しているところ</summary>
    public override bool IsFinalizing => !_finalized && (_assumedDone || StateNow == CoreWebView2DownloadState.Completed);
    public override bool IsInterrupted => _workLost || !_assumedDone && StateNow == CoreWebView2DownloadState.Interrupted && !IsPaused && !IsResuming;

    /// <summary>「中止」ボタンを押せるか（進行中で、まだ中止を要求していないとき）</summary>
    public override bool IsPaused
    {
        get
        {
            if (!_paused || _resuming || _cancelRequested || _assumedDone) return false;
            var st = StateNow;
            if (st == CoreWebView2DownloadState.InProgress) return true;
            return st == CoreWebView2DownloadState.Interrupted
                   && SafeInterruptReason() != CoreWebView2DownloadInterruptReason.UserCanceled
                   && SafeCanResume();
        }
    }
    /// <summary>再開を要求して、進行中に戻るのを待っている間</summary>
    public override bool IsResuming
        => _resuming && !_cancelRequested && !_assumedDone
           && StateNow == CoreWebView2DownloadState.Interrupted
           && DateTime.UtcNow - _resumeAtUtc < TimeSpan.FromSeconds(8);
    public override bool CanPause => InProgress && !IsPaused && !IsResuming && !_cancelRequested;
    public override bool CanResume => _renameFailed || (IsPaused && !_cancelRequested);
    private bool _renameFailed;
    private bool _workLost;                  // 仕上げの時点で、作業用ファイルがなくなっていた
    private volatile bool _moveEnded = true; // 名前を戻す作業（別スレッド）が終わっているか
    public override bool CanCancel => InProgress && !_cancelRequested;
    /// <summary>「開く」ボタンを押せるか</summary>
    public override bool CanOpen => IsCompleted && !_renameFailed;

    private long Total
    {
        get
        {
            try { _total = (long)(Op.TotalBytesToReceive ?? 0); } catch (Exception ignoredEx5) { Program.LogIgnored("DownloadItem.Total", ignoredEx5); }
            return _total;
        }
    }
    /// <summary>これまでに受け取ったバイト数（タスクバーの進捗表示などで使う）</summary>
    public override long BytesReceived => BytesNow;
    /// <summary>全体のバイト数（サーバーが教えてくれないときは 0）</summary>
    public override long TotalBytes => Total;
    public override bool Indeterminate => InProgress && !IsPaused && Total <= 0;
    public override double Progress
        => IsCompleted ? 100 : Total > 0 ? Math.Min(100.0, BytesNow * 100.0 / Total) : 0;

    public override string Status
    {
        get
        {
            if (IsFinalizing) return "仕上げています...";
            if (_workLost) return "失敗しました（作業用ファイルがなくなりました）";
            if (_renameFailed) return "名前を戻せませんでした（「再開」でやり直せます）";
            if (_assumedDone) return "完了 - " + FormatSize(_assumedSize);
            if (IsPaused) return "一時停止中 - " + FormatSize(BytesNow);
            if (IsResuming) return "再開しています...";
            switch (StateNow)
            {
                case CoreWebView2DownloadState.Completed:
                    return "完了 - " + FormatSize(BytesNow);
                case CoreWebView2DownloadState.Interrupted:
                    return SafeInterruptReason() == CoreWebView2DownloadInterruptReason.UserCanceled || _cancelRequested
                        ? "中止しました"
                        : "失敗しました";
                default:
                    if (_cancelRequested) return "中止しています...";
                    if (IsPaused) return "一時停止中 - " + FormatSize(BytesNow);
                    return (Total > 0
                        ? $"{FormatSize(BytesNow)} / {FormatSize(Total)}"
                        : FormatSize(BytesNow)) + SpeedText();
            }
        }
    }

    private bool SafeCanResume()
    {
        try { return Op.CanResume; }
        catch (Exception ex) { Program.LogIgnored("DownloadItem.CanResume", ex); return true; }
    }

    /// <summary>再開を要求したあと、状態が進行中に戻ったら、一時停止の記録を消す</summary>
    private void SyncPauseState()
    {
        if (_resuming && StateNow == CoreWebView2DownloadState.InProgress) { _resuming = false; _paused = false; }
    }

    private CoreWebView2DownloadInterruptReason SafeInterruptReason()
    {
        try { return Op.InterruptReason; }
        catch (Exception ignoredEx6) { Program.LogIgnored("DownloadItem.InterruptReason", ignoredEx6); return CoreWebView2DownloadInterruptReason.None; }
    }

    /// <summary>
    /// 一定間隔で呼ばれる。通知が来ていなくても、状態とバイト数を読み直して画面を更新する。
    /// 進行中のまま長く変化がなく、ファイルが出来上がっているとき（WebView2 の通知が途切れたとき）は、完了とみなす
    /// </summary>
    private void Poll()
    {
        if (_assumedDone) { _timer.Stop(); return; }
        SyncPauseState();
        // 再開を要求してから一定時間たっても進行中に戻らないときは、再開待ちをやめる（一時停止中に戻し、もう一度再開できるようにする）
        if (_resuming && StateNow == CoreWebView2DownloadState.Interrupted
            && DateTime.UtcNow - _resumeAtUtc >= TimeSpan.FromSeconds(8))
            _resuming = false;
        long b = BytesNow;
        if (b != _lastBytes) { _lastBytes = b; _lastChangeUtc = DateTime.UtcNow; _dirty = true; }
        if (!InProgress)
        {
            _dirty = false; ResetSpeed(); Refresh(); _timer.Stop();
            if (StateNow == CoreWebView2DownloadState.Completed) BeginFinalize();   // 状態の通知が来なかった場合も、ここで名前を戻す
            return;   // 状態の通知が来なかった場合も、ここで終わらせる
        }
        if (IsPaused || IsResuming) { _lastChangeUtc = DateTime.UtcNow; ResetSpeed(); Refresh(); return; }   // 一時停止中・再開待ちは、完了とみなさない
        UpdateSpeed(b);

        if (!_everPaused && DateTime.UtcNow - _lastChangeUtc > TimeSpan.FromSeconds(5) && LooksFinishedOnDisk(out var size))
        {
            _assumedDone = true;
            _assumedSize = size;
            _dirty = false;
            Refresh();
            _timer.Stop();
            BeginFinalize();
            return;
        }
        if (_dirty) { _dirty = false; Refresh(); }
    }

    /// <summary>保存先に、このダウンロードで書かれた完成したファイル（作業中の .crdownload ではない。作業用の .ncdownload は、名前を戻す前の完成品として扱う）があるか</summary>
    private bool LooksFinishedOnDisk(out long size)
    {
        size = 0;
        try
        {
            var p = FilePath;
            if (string.IsNullOrEmpty(p) || !File.Exists(p) || File.Exists(p + ".crdownload")) return false;
            var fi = new FileInfo(p);
            if (fi.Length <= 0 || fi.LastWriteTimeUtc < StartedAt.AddSeconds(-2)) return false;   // 以前からあった別のファイルではない
            var total = Total;
            if (total > 0 && fi.Length < total) return false;   // 全体の大きさに満たないものは、途中のファイル
            size = fi.Length;
            return true;
        }
        catch (Exception ignoredEx7) { Program.LogIgnored("DownloadItem.LooksFinishedOnDisk", ignoredEx7); return false; }
    }

    /// <summary>アプリの終了時に呼ぶ。名前を戻している途中なら、終わるまで待つ（最長8秒）</summary>
    public void WaitForFinalize()
    {
        for (int i = 0; i < 160 && !_moveEnded; i++) Thread.Sleep(50);
    }

    /// <summary>
    /// 受信が終わったら、作業用ファイル（名前.ncdownload）を本来の名前に戻す。
    /// ウイルス対策ソフトなどがファイルを掴んでいて失敗することがあるので、少し待って何度かやり直す。
    /// どうしても戻せないときは、作業用の名前のまま残して「完了」にする（中身は完成している）
    /// </summary>
    private void BeginFinalize()
    {
        if (_finalized || _finalizing) return;
        _finalizing = true;
        _moveEnded = false;
        string work = "";
        try { work = Op.ResultFilePath ?? ""; } catch (Exception ex) { Program.LogIgnored("DownloadItem.Finalize.Path", ex); }
        if (string.IsNullOrEmpty(work)) work = _filePath;
        string target = _finalPath;
        bool overwriteOk = _overwriteOk;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        _ = Task.Run(async () =>
        {
            string result = work;   // 戻せなかったときは、作業用の名前のまま
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    try
                    {
                        if (!File.Exists(work)) break;   // 消された。同じ名前の古いファイルを、完成品とはみなさない
                        var dest = target;
                        if (File.Exists(dest) && !overwriteOk) dest = UniqueBeside(dest);   // 待っている間に同じ名前ができていたら、別の名前にする
                        File.Move(work, dest, overwriteOk);
                        result = dest;
                        break;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    await Task.Delay(300);
                }
            }
            catch (Exception ex) { Program.LogIgnored("DownloadItem.Finalize", ex); }
            bool lost = string.Equals(result, work, StringComparison.OrdinalIgnoreCase) && !File.Exists(work);
            _moveEnded = true;
            void done()
            {
                _workLost = lost;
                _renameFailed = string.Equals(result, work, StringComparison.OrdinalIgnoreCase) && File.Exists(work);
                if (!_renameFailed) _finalPath = result;
                _finalized = true;
                _finalizing = false;
                Refresh();
                OnChanged(nameof(FileName));
            }
            if (dispatcher != null) { try { _ = dispatcher.BeginInvoke(new Action(done)); } catch (Exception ex) { Program.LogIgnored("DownloadItem.Finalize.Invoke", ex); done(); } }
            else done();
        });
    }

    /// <summary>「名前 (2).拡張子」の形で、まだ無い名前を探す</summary>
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

    public override void Pause()
    {
        if (!CanPause) return;
        // 通知が先に届いても失敗と誤認しないよう、呼ぶ前に印を付ける
        _paused = true; _resuming = false; _everPaused = true;
        ResetSpeed();
        try { Op.Pause(); Refresh(); }
        catch (Exception ex) { Program.LogIgnored("DownloadItem.Pause", ex); _paused = false; Refresh(); }
    }
    public override void Resume()
    {
        if (!CanResume) return;
        if (_renameFailed) { _renameFailed = false; _finalized = false; BeginFinalize(); Refresh(); return; }
        _resuming = true; _resumeAtUtc = DateTime.UtcNow;
        ResetSpeed();
        try { Op.Resume(); }
        catch (Exception ex) { Program.LogIgnored("DownloadItem.Resume", ex); _resuming = false; }
        if (!_timer.IsEnabled) _timer.Start();
        Refresh();
    }

    /// <summary>ダウンロードを中止する</summary>
    public override void Cancel()
    {
        if (!InProgress) return;
        _cancelRequested = true;
        try { Op.Cancel(); }
        catch (Exception ignoredEx1) { Program.LogIgnored("DownloadItem.Cancel", ignoredEx1); _cancelRequested = false; }
        Refresh();
    }

    /// <summary>直近の受信量から、速さ（バイト/秒）を求める。表示が変わるときは、画面を更新する印を付ける</summary>
    private void UpdateSpeed(long bytes)
    {
        var now = DateTime.UtcNow;
        _samples.Enqueue((now, bytes));
        while (_samples.Count > 1 && now - _samples.Peek().At > SpeedWindow) _samples.Dequeue();
        var first = _samples.Peek();
        var seconds = (now - first.At).TotalSeconds;
        // 測り始めて1秒たつまでは、ぶれが大きいので出さない。受信量が減った（やり直した）ときも出さない
        _speed = seconds >= 1.0 && bytes >= first.Bytes ? (bytes - first.Bytes) / seconds : 0;
        var text = SpeedText();
        if (text != _speedText) { _speedText = text; _dirty = true; }   // 受信量が変わらず止まっているときも、表示を直す
    }

    private void ResetSpeed()
    {
        _samples.Clear();
        _speed = 0;
        _speedText = "";
    }

    /// <summary>「 - 3.2 MB/s - 残り 約1分20秒」の形の文字（速さが測れないときは空）。全体の大きさが分からないときは、速さだけ</summary>
    private string SpeedText()
    {
        if (_speed <= 0) return "";
        var text = " - " + FormatSize((long)_speed) + "/s";
        var total = Total;
        if (total > 0)
        {
            var remain = total - BytesNow;
            if (remain > 0) text += " - 残り 約" + FormatDuration(remain / _speed);
        }
        return text;
    }

    /// <summary>残り時間を「42秒」「3分05秒」「1時間20分」の形にする（秒は切り上げ）</summary>
    private static string FormatDuration(double seconds)
    {
        long s = (long)Math.Ceiling(Math.Max(seconds, 1));
        if (s < 60) return s + "秒";
        if (s < 3600) return $"{s / 60}分{s % 60:00}秒";
        if (s < 100 * 3600) return $"{s / 3600}時間{s % 3600 / 60}分";
        return "100時間以上";
    }

    private static string FormatSize(long bytes)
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
                                  nameof(IsInterrupted), nameof(Indeterminate), nameof(CanCancel), nameof(CanOpen), nameof(IsPaused), nameof(IsResuming), nameof(CanPause), nameof(CanResume) })
            OnChanged(n);
    }
}
