using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>
/// JSON ファイルへの保存を、負荷の小さい形で行う部品（履歴・セッション・お気に入りで共通）。
///  ・Schedule(): すぐには書かず、最後の変更から一定時間たってから1回だけ書く（連続した変更は1回にまとまる）。
///    変更が続いても、最初の変更から maxWait を超えたら書く
///  ・JSON化とファイル出力はバックグラウンドで行うので、画面（UIスレッド）を止めない
///  ・前回書いた内容と同じなら、ファイルには書かない
///  ・一時ファイルに書いてから置き換えるので、書き込み中に終了しても元のファイルが壊れない
///  ・Flush(): 終了時などに、溜まっている分を書き終えるまで待つ（最大5秒。UIスレッドが止まるのは終了時だけ）
///  ・Now(): すぐ書く手配をする（待たない。書き込みは順番に行われ、終了時の Flush が全部の完了を待つ）
///  ・書き込みに失敗したとき（ディスクの空き不足など）は、crash.log に残して1回だけ画面で知らせ、
///    その分は「未保存」のままにする。変更がなくても、少し待って自動で書き直す（4秒→8秒→…最大60秒の間隔）。
///    終了時の Flush は、失敗が残っていればもう一度だけ書き直す
/// Schedule / Flush / Now は UI スレッドから呼ぶこと
/// </summary>
public sealed class DeferredJsonWriter<T>
{
    private readonly string _path;
    private readonly Func<T> _snapshot;
    private readonly TimeSpan _delay;
    private readonly TimeSpan _maxWait;

    private DispatcherTimer? _timer;
    private DateTime _firstPending;
    private bool _dirty;

    // 書き込みの失敗の記録。書き込みは別スレッドで行うので、画面スレッドを経由せずに直接立てる
    // （終了時など、画面スレッドに戻せない場面でも、失敗を見落とさないため）
    private int _failed;            // 1: 直近の書き込みが失敗している（成功すると 0 に戻る）
    private int _failCount;         // 連続した失敗の回数（再試行の間隔を延ばすため）
    private DispatcherTimer? _retryTimer;

    // 書き込みは順番どおりに1つずつ行う（古い内容が後から上書きしないように、Task をつないでいく）
    private Task _chain = Task.CompletedTask;
    private string? _lastJson;   // _chain 上でしか触らない

    /// <param name="path">保存先</param>
    /// <param name="snapshot">保存する内容の複製を作る（UIスレッドで呼ばれる。以後に変更されない物を返すこと）</param>
    public DeferredJsonWriter(string path, Func<T> snapshot, TimeSpan delay, TimeSpan? maxWait = null)
    {
        _path = path;
        _snapshot = snapshot;
        _delay = delay;
        _maxWait = maxWait ?? TimeSpan.FromSeconds(15);
        ExitFlush.Register(StartFlush);
    }

    /// <summary>変更があったことを知らせる。実際の保存は少し後にまとめて行われる</summary>
    public void Schedule()
    {
        _dirty = true;
        _timer ??= CreateTimer();
        var now = DateTime.UtcNow;
        if (!_timer.IsEnabled)
        {
            _firstPending = now;
            _timer.Start();
        }
        else if (now - _firstPending < _maxWait)
        {
            _timer.Stop();   // 待ち直し（変更が続いている間は書かない）
            _timer.Start();
        }
    }

    /// <summary>溜まっている分をいますぐ書き、書き終わるまで待つ（アプリ終了時用）</summary>
    public void Flush()
    {
        StartFlush();
        // 終了時は ExitFlush が決めた全体の期限までしか待たない（保存先が多くても、終了が長引かないように）
        try { _chain.Wait(ExitFlush.Remaining(TimeSpan.FromSeconds(5))); } catch (Exception ignoredEx1) { Program.LogIgnored("DeferredJsonWriter.Flush", ignoredEx1); }

        // 書き込みが失敗していたら（一時的な失敗かもしれないので）終了前にもう一度だけ書き直す
        if (Volatile.Read(ref _failed) == 1)
        {
            StartFlush();
            try { _chain.Wait(ExitFlush.Remaining(TimeSpan.FromSeconds(5))); } catch (Exception ignoredEx1b) { Program.LogIgnored("DeferredJsonWriter.Flush", ignoredEx1b); }
        }
    }

    /// <summary>溜まっている分を、待たずに書く手配だけする（ExitFlush.Begin から、全部の保存先に対して呼ばれる）</summary>
    private void StartFlush()
    {
        _timer?.Stop();
        Enqueue();
    }

    /// <summary>
    /// 変更したうえで、いますぐ書く手配をする（履歴の全削除など、すぐ反映したいとき）。
    /// 書き終わるまでは待たない（画面を止めないため）。メモリ上の内容はすでに新しく、
    /// アプリの終了時は Flush が、これまでに頼んだ書き込みの完了を待つ
    /// </summary>
    public void Now()
    {
        _dirty = true;
        _timer?.Stop();
        Enqueue();
    }

    private DispatcherTimer CreateTimer()
    {
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = _delay };
        t.Tick += (_, _) =>
        {
            t.Stop();
            Enqueue();
        };
        return t;
    }

    private void Enqueue()
    {
        // 前回の書き込みが失敗しているときは、変更がなくても書き直す（_lastJson は成功したときしか更新しない）
        bool retry = Interlocked.Exchange(ref _failed, 0) == 1;
        if (!_dirty && !retry) return;
        _dirty = false;
        T snap;
        try { snap = _snapshot(); }
        catch (Exception ignoredEx2)
        {
            Program.LogIgnored("DeferredJsonWriter.Enqueue", ignoredEx2);
            // 複製を作れなかったので、この変更は未保存のまま。_dirty を戻し、失敗の印も立てて、少し待ってから書き直す
            // （戻さないと、次に Schedule() が呼ばれるまで、この変更が黙って失われる）
            _dirty = true;
            Interlocked.Exchange(ref _failed, 1);
            ScheduleRetry(Interlocked.Increment(ref _failCount));
            return;
        }
        _chain = _chain.ContinueWith(_ => Write(snap), TaskScheduler.Default);
    }

    private void Write(T snap)
    {
        try
        {
            var json = JsonSerializer.Serialize(snap);
            if (json == _lastJson) { MarkSaved(); return; }   // 前回と同じなら書かない（保存済み）

            // 一時ファイルに書いてから置き換える（書き込み中に終了しても元のファイルが壊れない）
            JsonFile.WriteAtomic(_path, json);
            _lastJson = json;
            MarkSaved();
        }
        catch (Exception ex)
        {
            OnWriteFailed(ex);
        }
    }

    /// <summary>書き込みが済んでいる状態（失敗の印と、連続失敗の回数を戻す）</summary>
    private void MarkSaved()
    {
        Interlocked.Exchange(ref _failed, 0);
        Interlocked.Exchange(ref _failCount, 0);
    }

    /// <summary>
    /// 保存に失敗したとき。ログに残し（画面での通知は Program 側で、同じ原因なら1回にまとめる）、
    /// 「未保存」の印を立てて、少し待ってから自動で書き直す。
    /// 印は別スレッドから直接立てる（画面スレッドが動かない終了時でも、Flush が見て書き直せるように）。
    /// 再試行のタイマーは画面スレッドで動かすので、そちらは BeginInvoke で頼む（実行されなくても、印は残る）
    /// </summary>
    private void OnWriteFailed(Exception ex)
    {
        try { Program.ReportBackground($"{Path.GetFileName(_path)} を保存できませんでした", ex); } catch (Exception ignoredEx4) { Program.LogIgnored("DeferredJsonWriter.OnWriteFailed", ignoredEx4); }
        Interlocked.Exchange(ref _failed, 1);
        int k = Interlocked.Increment(ref _failCount);
        try { Application.Current?.Dispatcher.BeginInvoke(new Action(() => ScheduleRetry(k))); } catch (Exception ignoredEx5) { Program.LogIgnored("DeferredJsonWriter.OnWriteFailed", ignoredEx5); }
    }

    /// <summary>書き直しの手配（画面スレッドで呼ぶ）。間隔は 4秒・8秒・16秒・32秒・以後60秒</summary>
    private void ScheduleRetry(int failCount)
    {
        try
        {
            _retryTimer ??= CreateRetryTimer();
            _retryTimer.Stop();
            _retryTimer.Interval = TimeSpan.FromSeconds(Math.Min(60, 2 << Math.Min(failCount, 5)));
            _retryTimer.Start();
        }
        catch (Exception ignoredEx6) { Program.LogIgnored("DeferredJsonWriter.ScheduleRetry", ignoredEx6); }
    }

    private DispatcherTimer CreateRetryTimer()
    {
        var t = new DispatcherTimer(DispatcherPriority.Background);
        t.Tick += (_, _) =>
        {
            t.Stop();
            Enqueue();   // 失敗の印が立っていれば、最新の内容で書き直す（もう保存できていれば何もしない）
        };
        return t;
    }
}

/// <summary>
/// アプリ終了時に、全部の保存先（履歴・セッション・お気に入りなど）の書き込みを一斉に始め、
/// 待つ時間を全体で一定に収める。
/// 以前は保存先ごとに順番に最大5秒ずつ待っていたため、ディスクが遅いと終了まで長くかかることがあった。
/// 書き込みは保存先ごとに別の Task なので、先に全部を始めておけば、待ち時間は一番遅い1つ分で済む
/// </summary>
public static class ExitFlush
{
    /// <summary>終了時に待つ時間の合計の上限</summary>
    public static readonly TimeSpan Total = TimeSpan.FromSeconds(4);

    private static readonly object Gate = new();
    private static readonly List<Action> Starters = new();
    private static DateTime _deadlineUtc = DateTime.MinValue;

    internal static void Register(Action start)
    {
        lock (Gate) Starters.Add(start);
    }

    /// <summary>全部の保存先の書き込みを始め、ここから Total 以内を待ち時間の期限にする（UIスレッドから呼ぶ）</summary>
    public static void Begin()
    {
        Action[] all;
        lock (Gate)
        {
            _deadlineUtc = DateTime.UtcNow + Total;
            all = Starters.ToArray();
        }
        foreach (var s in all)
            try { s(); } catch (Exception ignoredEx6) { Program.LogIgnored("DeferredJsonWriter.Begin", ignoredEx6); }
    }

    /// <summary>期限を解除する。終了処理が終わったとき、また、エクスポート前の保存のように期限なしで待ちたいときに呼ぶ</summary>
    public static void End()
    {
        lock (Gate) _deadlineUtc = DateTime.MinValue;
    }

    /// <summary>期限までの残り時間（max を超えない。期限が決まっていなければ max）</summary>
    public static TimeSpan Remaining(TimeSpan max)
    {
        DateTime d;
        lock (Gate) d = _deadlineUtc;
        if (d == DateTime.MinValue) return max;
        var left = d - DateTime.UtcNow;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        return left < max ? left : max;
    }
}
