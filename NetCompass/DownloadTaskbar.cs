using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>
/// ダウンロードの進み具合を、タスクバーのアイコン（ボタン）に緑の帯で表す。
/// ・進行中のダウンロードが複数あるときは、全体（受け取った量の合計 ÷ 全体の大きさの合計）で表す。
///   途中で1つ終わっても帯が戻らないよう、動いている間に終わった分も数える。
/// ・全体の大きさが分からないものだけのときは「流れる帯」、すべて一時停止中のときは黄色の帯
/// ・Stealth ウィンドウのダウンロードは、Stealth ウィンドウのタスクバーにだけ出す
/// </summary>
public static class DownloadTaskbar
{
    private static bool _started;
    private static bool _pending;
    // 進行中のダウンロードがある間だけ覚えておく組（終わったものも含めて、全体の割合を計算するため）
    private static readonly HashSet<DownloadItem> BatchNormal = new();
    private static readonly HashSet<DownloadItem> BatchAll = new();

    /// <summary>ウィンドウをタスクバーの表示の対象にする（ウィンドウを作るときに呼ぶ）</summary>
    public static void Attach(Window w)
    {
        Start();
        w.TaskbarItemInfo ??= new TaskbarItemInfo();
        Update();
    }

    private static void Start()
    {
        if (_started) return;
        _started = true;
        App.Downloads.CollectionChanged += OnCollectionChanged;
        foreach (var d in App.Downloads) d.PropertyChanged += OnItemChanged;
    }

    private static void OnCollectionChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var d in App.Downloads) { d.PropertyChanged -= OnItemChanged; d.PropertyChanged += OnItemChanged; }
        }
        else
        {
            if (e.OldItems != null) foreach (DownloadItem d in e.OldItems) d.PropertyChanged -= OnItemChanged;
            if (e.NewItems != null) foreach (DownloadItem d in e.NewItems) d.PropertyChanged += OnItemChanged;
        }
        Schedule();
    }

    private static void OnItemChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadItem.Progress) or nameof(DownloadItem.InProgress)
            or nameof(DownloadItem.IsPaused) or nameof(DownloadItem.Indeterminate))
            Schedule();
    }

    /// <summary>進捗の通知は頻繁に来るので、まとめて1回だけ更新する</summary>
    private static void Schedule()
    {
        if (_pending) return;
        var app = Application.Current;
        if (app == null) return;
        _pending = true;
        app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Update));
    }

    private static void Update()
    {
        _pending = false;
        var app = Application.Current;
        if (app == null) return;

        var normal = Compute(false, BatchNormal);
        var all = Compute(true, BatchAll);
        foreach (var w in app.Windows.OfType<MainWindow>().ToList())
        {
            var (state, value) = w.IsStealth ? all : normal;
            var info = w.TaskbarItemInfo ??= new TaskbarItemInfo();
            if (info.ProgressState != state) info.ProgressState = state;
            if (Math.Abs(info.ProgressValue - value) > 0.0005) info.ProgressValue = value;
        }
    }

    private static (TaskbarItemProgressState State, double Value) Compute(bool includeStealth, HashSet<DownloadItem> batch)
    {
        bool Counts(DownloadItem d) => includeStealth || !d.IsStealth;

        var active = App.Downloads.Where(d => Counts(d) && d.InProgress).ToList();
        if (active.Count == 0) { batch.Clear(); return (TaskbarItemProgressState.None, 0); }

        batch.RemoveWhere(d => !App.Downloads.Contains(d));   // 一覧から消されたもの
        foreach (var d in active) batch.Add(d);

        // 全体の割合：進行中のものと、動いている間に完了したもの（失敗・中止したものは数えない）
        long total = 0, got = 0;
        foreach (var d in batch)
        {
            if (d.IsCompleted)
            {
                long size = d.BytesReceived;
                total += size; got += size;
            }
            else if (d.InProgress && d.TotalBytes > 0)
            {
                total += d.TotalBytes;
                got += Math.Min(d.BytesReceived, d.TotalBytes);
            }
        }

        bool allPaused = active.All(d => d.IsPaused);
        if (total <= 0)
            return (allPaused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Indeterminate, 0);
        double v = Math.Clamp((double)got / total, 0, 1);
        return (allPaused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal, v);
    }
}
