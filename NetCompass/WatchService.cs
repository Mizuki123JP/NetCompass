using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// ウォッチの確認を、バックグラウンドで軽く行う。
///  ・タブとは別に、確認するときだけ小さな WebView2 を1つ起動する（画面には出さない）。確認が終わって少したつと破棄する。
///    なので、監視しているページのタブが「休止」していても（WebView2 を手放していても）、ウォッチは続く
///  ・確認する WebView2 は、画像・動画・フォントを読み込まず、音も出さず、広告ブロックも効く。確認は1件ずつ順番に行う
///  ・MiniView で「ウォッチ専用の小窓」を開いている項目は、その小窓が自分で確認するので、ここでは確認しない
///    （定期確認・いますぐ確認のどちらも除外する。予約済み・確認中の項目も、小窓が開いたら取りやめる／結果を捨てる）
/// すべて UI スレッドで動かす
/// </summary>
public static class WatchService
{
    private static DispatcherTimer? _timer;
    private static DispatcherTimer? _idleTimer;
    private static readonly Queue<string> _queue = new();
    private static readonly HashSet<string> _queued = new();
    private static readonly HashSet<string> _liveViews = new();
    private static bool _running;
    // 読み込めなかった項目は、次の確認時刻（最大7日先）まで待たず、少ししてから数回だけ取り直す
    // （ログイン直後でネットワークがまだ使えないときなど、一時的な失敗で通知を逃さないため）。保存はしない
    private const int RetryMinutes = 2, RetryMax = 3;
    /// <summary>時計が戻されたと見なす幅（ミリ秒）。これを超えて保存時刻が「未来」なら、期限が来たものとして扱う</summary>
    private const long ClockBackToleranceMs = 60_000;
    private static readonly Dictionary<string, (long Due, int Count)> _retry = new();
    private static readonly HashSet<string> _recheck = new();   // 確認の最中に「いますぐ確認」された項目（いまの確認が終わったら、もう一度確認する）
    // 読み込めない確認が続けて何回になったら知らせるか（一時的な通信の失敗では騒がない。再試行の分も1回に数える）
    private const int ErrorNotifyAfter = 5;
    // MiniView の小窓から「背景の確認と同じ見え方で、確認し直して」と頼まれた項目（値は、通知しないか）。
    // 小窓が開いている項目は、ふだんは確認しないが、これだけは確認して結果を反映する
    private static readonly Dictionary<string, bool> _force = new();
    private static string? _current;   // いま確認している最中の項目（確認が長引いても、同じ項目を重ねて予約しないため）

    private static HwndSource? _host;
    private static CoreWebView2Controller? _ctl;

    /// <summary>15秒ごとに、確認する時間になった項目を探す（間隔を1分にしても、ずれて2分おきにならないよう細かく見る）</summary>
    public static void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    /// <summary>終了時：確認用の WebView2 を片づける</summary>
    public static void Shutdown()
    {
        try { _timer?.Stop(); } catch (Exception ex) { Program.LogIgnored("WatchService.Shutdown", ex); }
        CloseChecker();
    }

    /// <summary>MiniView のウォッチ専用の小窓が開いている間は、その項目をここで確認しない</summary>
    public static void SetLiveView(string id, bool live)
    {
        if (live)
        {
            _liveViews.Add(id);
            // 予約済みの分は、取り出す時に除外する（RunQueueAsync）。確認の最中だった分は、結果を捨てる（RunQueueAsync）。
            // ここで MiniView 側が値を先に反映するので、古い取得結果で上書きされないようにする
            _retry.Remove(id);
        }
        else _liveViews.Remove(id);
    }

    public static bool IsBusy => _running || _queue.Count > 0;

    private static void Tick()
    {
        if (!App.Settings.Data.WatchEnabled) return;
        var now = WatchStore.Now();
        foreach (var w in WatchStore.All())
        {
            if (!w.Enabled || _liveViews.Contains(w.Id)) continue;
            // 時計が戻された（時刻の自動修正・手動変更）と、保存してある時刻が「未来」になる。そのまま比べると、
            // 時計が追いつくまで確認が止まってしまう。許容を超えて戻っているときは、期限が来たものとして確認する
            // （確認すると LastChecked が現在の時刻に直る）
            if (_retry.TryGetValue(w.Id, out var rt))
            {
                if (now < rt.Due && rt.Due - now <= RetryMinutes * 60_000L + ClockBackToleranceMs) continue;
            }
            else
            {
                long elapsed = now - w.LastChecked;
                if (elapsed >= -ClockBackToleranceMs && elapsed < (long)w.IntervalMinutes * 60_000) continue;
            }
            Enqueue(w.Id);
        }
        _ = RunQueueAsync();
    }

    private static void Enqueue(string id)
    {
        if (id == _current) return;   // 確認中の項目は、終わるまで待つ
        if (_queued.Add(id)) _queue.Enqueue(id);
    }

    /// <summary>
    /// 選んだ項目を、時間を待たずにいますぐ確認する（有効・無効にかかわらず）。
    /// MiniView の小窓で開いている項目は、その小窓が確認しているので除外する。除外した件数を返す
    /// </summary>
    public static int CheckNow(IEnumerable<string> ids)
    {
        int skipped = 0;
        foreach (var id in ids)
        {
            if (_liveViews.Contains(id)) { skipped++; continue; }
            if (id == _current) { _recheck.Add(id); continue; }   // 確認中の項目は、終わったあとにもう一度確認する（黙って捨てない）
            Enqueue(id);
        }
        _ = RunQueueAsync();
        return skipped;
    }

    private static async Task RunQueueAsync()
    {
        if (_running || _queue.Count == 0) return;   // 予約が無いのに走らせない（確認用の WebView2 を手放すタイマーを、毎回リセットしないため）
        _running = true;
        try
        {
            while (_queue.Count > 0)
            {
                var id = _queue.Dequeue();
                _queued.Remove(id);
                if (_liveViews.Contains(id) && !_force.ContainsKey(id)) continue;   // 予約したあとで MiniView の小窓が開いた項目は、確認しない
                var item = WatchStore.Get(id);
                if (item == null) continue;
                _current = id;
                try
                {
                    // 変化を知らせるときに添付するスクリーンショットは、値が前と変わりそうなときだけ撮る（ページを開いている間でないと撮れないため、ここで判断する）
                    string? baseText = item.LastText;
                    var work = FetchAsync(item.Url, item.Selector,
                        t => baseText != null && WatchStore.Limit(t, item.Selector) != baseText);
                    var done = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(75)));
                    if (done == work)
                    {
                        var (status, text, shot) = await work;
                        // 確認している間に MiniView の小窓が開いたら、この結果は古いので捨てる（小窓側の結果を優先する）
                        if (!_liveViews.Contains(item.Id) || _force.ContainsKey(item.Id)) ApplyResult(item.Id, status, text, silent: _force.TryGetValue(item.Id, out var fs1) && fs1, shot: shot);
                    }
                    else
                    {
                        _ = work.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);   // 後から失敗しても、例外を握りつぶす
                        CloseChecker();   // 固まっていたら作り直す
                        if (!_liveViews.Contains(item.Id) || _force.ContainsKey(item.Id)) ApplyResult(item.Id, "error", null, silent: _force.TryGetValue(item.Id, out var fs2) && fs2);
                    }
                }
                finally
                {
                    _current = null;
                    _force.Remove(id);
                    if (_recheck.Remove(id) && !_liveViews.Contains(id)) Enqueue(id);
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("WatchService.RunQueueAsync", ex); }
        finally
        {
            _running = false;
            StartIdleClose();
        }
    }

    /// <summary>
    /// MiniView の小窓が「中身が変わったようだ」と気づいたとき、背景の確認と同じ見え方（画面の幅・非表示ルールなど）で確認し直してもらう。
    /// 小窓で読んだ文字は、見え方が違うので保存せず、保存する値はいつもこの確認で取る（誤った「変化」を防ぐため）。
    /// silent=true は、小窓を見ているときで、値は更新するが通知は出さない。いま確認中の項目のときは false（あとでもう一度頼む）
    /// </summary>
    public static bool CheckFromLiveView(string id, bool silent)
    {
        if (id == _current) return false;
        _force[id] = silent;
        Enqueue(id);
        _ = RunQueueAsync();
        return true;
    }

    /// <summary>MiniView の小窓で、ページが読めて場所が見えたとき：最終確認の時刻と状態だけを更新する（値は保存しない）</summary>
    public static void TouchOk(string id)
    {
        _retry.Remove(id);
        WatchStore.Update(id, w =>
        {
            if (w.LastText == null) return;   // まだ基準の値が無い項目は、確認の結果で決める
            w.LastChecked = WatchStore.Now();
            w.Status = "ok";
            w.FailCount = 0;
            w.ErrorCount = 0;
            w.LostNotified = false;
            w.ErrorNotified = false;
        });
    }

    // ───────── 確認用の WebView2 ─────────

    private static void StartIdleClose()
    {
        _idleTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _idleTimer.Tick -= IdleTick;
        _idleTimer.Tick += IdleTick;
        _idleTimer.Stop();
        _idleTimer.Start();
    }

    private static void IdleTick(object? s, EventArgs e)
    {
        _idleTimer?.Stop();
        if (!_running && _queue.Count == 0) CloseChecker();   // 使っていない間は、WebView2 を手放してメモリを返す
    }

    private static string? _baseUa;   // WebView2 の標準のユーザーエージェント（確認用ブラウザーを作った時点のもの）

    /// <summary>環境設定のユーザーエージェントの変更を、動いている確認用ブラウザーにも反映する（次に作り直されるまで古いままにしない）</summary>
    internal static void RefreshUserAgent()
    {
        try
        {
            if (_ctl?.CoreWebView2 is not { } core || string.IsNullOrEmpty(_baseUa)) return;
            core.Settings.UserAgent = App.Settings.BuildUserAgent(_baseUa) ?? _baseUa;
            ClientHints.Apply(core, core.Settings.UserAgent);
        }
        catch (Exception ex) { Program.LogIgnored("WatchService.RefreshUserAgent", ex); }
    }

    private static int _checkerGen;   // CloseChecker のたびに増やす（作成の途中で閉じられたかを知るため）

    private static void CloseChecker()
    {
        Interlocked.Increment(ref _checkerGen);
        var ctl = _ctl; var host = _host;
        _ctl = null; _host = null;
        try { ctl?.Close(); } catch (Exception ex) { Program.LogIgnored("WatchService.CloseChecker", ex); }
        try { host?.Dispose(); } catch (Exception ex) { Program.LogIgnored("WatchService.CloseChecker", ex); }
    }

    private static async Task<CoreWebView2> EnsureCheckerAsync()
    {
        _idleTimer?.Stop();
        if (_ctl?.CoreWebView2 is { } alive) return alive;
        CloseChecker();
        int gen = Volatile.Read(ref _checkerGen);

        var env = await MainWindow.GetEnvAsync();
        // Window ではなく、表示しない最上位の HWND を使う（Window だと、最後のウィンドウを閉じても終了しなくなるため）
        var p = new HwndSourceParameters("NetCompassWatchHost", 1024, 768)
        {
            PositionX = -32000,
            PositionY = -32000,
            WindowStyle = unchecked((int)0x80000000),   // WS_POPUP（WS_VISIBLE なし＝表示しない）
            ExtendedWindowStyle = 0x00000080 | 0x08000000,   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
        };
        var src = new HwndSource(p);
        try
        {
            var ctl = await env.CreateCoreWebView2ControllerAsync(src.Handle);
            // 作っている間に CloseChecker（時間切れの作り直しなど）が呼ばれていたら、これは古い要求。
            // 新しい確認用 WebView を上書きして残してしまわないよう、いま作ったものは閉じる
            if (gen != Volatile.Read(ref _checkerGen) || _ctl != null)
            {
                try { ctl.Close(); } catch (Exception ex) { Program.LogIgnored("WatchService.EnsureCheckerAsync", ex); }
                throw new OperationCanceledException("確認用の WebView は作り直されました");
            }
            ctl.Bounds = new System.Drawing.Rectangle(0, 0, 1024, 768);
            ctl.IsVisible = true;
            var core = ctl.CoreWebView2;
            Configure(core);
            _host = src; _ctl = ctl;
            return core;
        }
        catch
        {
            try { src.Dispose(); } catch (Exception ex) { Program.LogIgnored("WatchService.EnsureCheckerAsync", ex); }
            throw;
        }
    }

    /// <summary>確認用なので、見えない前提で軽くする（音・ダウンロード・ポップアップ・権限の確認はすべて断る）</summary>
    private static void Configure(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        _baseUa = core.Settings.UserAgent;
        var ua = App.Settings.BuildUserAgent(_baseUa);
        if (!string.IsNullOrEmpty(ua)) core.Settings.UserAgent = ua;
        ClientHints.Apply(core, core.Settings.UserAgent);
        core.IsMuted = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;   // 見えない所で外部アプリを起動させない
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; };
        core.ScriptDialogOpening += (_, _) => { /* 受け入れない＝キャンセル */ };
        core.BasicAuthenticationRequested += (_, e) => { e.Cancel = true; };
        core.ClientCertificateRequested += (_, e) => { e.Cancel = true; };

        // 画像・動画・フォントは、文字を取り出すのに要らないので読み込まない。
        // ただし、通知にスクリーンショットを添付する設定がオンのときは、見た目を残すため画像とフォントは読み込む（動画は読み込まない）
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Image);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Media);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Font);
        core.WebResourceRequested += (_, e) =>
        {
            try
            {
                bool keep = App.Settings.Data.WatchNotifyScreenshot
                    && e.ResourceContext is CoreWebView2WebResourceContext.Image or CoreWebView2WebResourceContext.Font;
                if (!keep && e.ResourceContext is CoreWebView2WebResourceContext.Image or CoreWebView2WebResourceContext.Media or CoreWebView2WebResourceContext.Font)
                    e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Blocked", "");
            }
            catch (Exception ex) { Program.LogIgnored("WatchService.Configure", ex); }
        };
        AdBlock.Attach(core, () => core.PageUrl(), () => { });
    }

    /// <summary>ページを読み込んで、要素の文字を取り出す。status: ok / notfound / error</summary>
    private static async Task<(string Status, string? Text, WatchShotResult? Shot)> FetchAsync(string url, string selector, Func<string, bool> wantShot)
    {
        CoreWebView2 core;
        try { core = await EnsureCheckerAsync(); }
        catch (Exception ex) { Program.LogIgnored("WatchService.FetchAsync", ex); return ("error", null, null); }

        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);   // 結果は HTTP ステータス（読み込めなかったときは -1）
        ulong lastId = 0;
        int lastCode = 0;
        bool settled = false;   // いまの移動（読み込み）が完了している。リダイレクトなどで次の移動が始まると false に戻る
        void Starting(object? s, CoreWebView2NavigationStartingEventArgs e) { lastId = e.NavigationId; settled = false; }
        void Completed(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (lastId == 0 || e.NavigationId != lastId) return;   // 前の確認の about:blank の完了は無視する
            lastCode = e.IsSuccess ? (int)e.HttpStatusCode : -1;
            settled = true;
            tcs.TrySetResult(lastCode);
        }
        core.NavigationStarting += Starting;
        core.NavigationCompleted += Completed;
        try
        {
            core.Navigate(url);
            var first = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(40)));
            if (first != tcs.Task) return ("error", null, null);
            // 読み込めなかった・HTTP のエラー（404 / 429 / 503 や、確認画面など）は、エラーページの文字を値にしてしまわないよう「読み込めない」とする
            if (lastCode < 0 || lastCode >= 400) return ("error", null, null);

            // 要素が出て、値が落ち着くまで待つ（最大12秒。あとから JavaScript で描画されるページ向け）。
            //  ・「読み込み中…」のような途中の文字や、リダイレクト前・ブラウザー確認中のページの文字を、基準の値にしてしまわないよう、
            //    続けて2回（約1秒）同じ値が取れるまでは確定しない
            //  ・読み込みの完了後に、JavaScript や meta によって別のページへ移ったときは、その読み込みが終わるまで待ち直す
            //  ・「ブラウザーの確認中」などの中間ページは、本物のページが出るまで待つ（出なければ、読み込めない扱い）
            const int PollMs = 500, MaxPollMs = 12_000, StableReads = 2;
            var sw = Stopwatch.StartNew();
            string? text = null, prev = null;
            int stable = 0;
            bool blocked = false;
            while (sw.ElapsedMilliseconds < MaxPollMs)
            {
                if (!settled) { text = null; prev = null; stable = 0; await Task.Delay(PollMs); continue; }
                ApplyHide(core);
                if (await IsInterstitialAsync(core)) { blocked = true; text = null; prev = null; stable = 0; await Task.Delay(PollMs); continue; }
                blocked = false;
                text = await ExtractAsync(core, selector);
                if (!string.IsNullOrEmpty(text))
                {
                    if (text == prev) { if (++stable >= StableReads) break; }
                    else { prev = text; stable = 0; }
                }
                else { prev = null; stable = 0; }
                await Task.Delay(PollMs);
            }
            if (!settled || blocked) return ("error", null, null);   // 待っても、別のページへ移っている途中・確認ページのまま
            if (lastCode < 0 || lastCode >= 400) return ("error", null, null);   // 移った先が、読み込めなかった・HTTP のエラー
            if (text == null) return ("notfound", null, null);
            WatchShotResult? shot = null;
            if (App.Settings.Data.WatchNotifyScreenshot && App.Settings.Data.WatchNotify && wantShot(text))
            {
                // 撮れなくても、確認の結果（文字）はそのまま使う
                var (img, err) = await WatchShot.CaptureAsync(core, selector);
                shot = new WatchShotResult(img, err);
            }
            return ("ok", text, shot);
        }
        catch (Exception ex) { Program.LogIgnored("WatchService.FetchAsync", ex); return ("error", null, null); }
        finally
        {
            // 75秒の待ちを過ぎて CloseChecker で破棄されたあとに、ここへ来ることがある（破棄済みの core は例外になるので、まとめて握る）
            try
            {
                core.NavigationStarting -= Starting;
                core.NavigationCompleted -= Completed;
            }
            catch (Exception ex) { Program.LogIgnored("WatchService.FetchAsync", ex); }
            try { core.Navigate("about:blank"); } catch (Exception ex) { Program.LogIgnored("WatchService.FetchAsync", ex); }
        }
    }

    /// <summary>いまのページが、ブラウザーの確認中・アクセス拒否などの中間ページか（調べられなかったときは false）</summary>
    private static async Task<bool> IsInterstitialAsync(CoreWebView2 core)
    {
        try { return await core.ExecuteScriptAsync(WatchScript.IsInterstitial) == "true"; }
        catch (Exception ex) { Program.LogIgnored("WatchService.IsInterstitialAsync", ex); return false; }
    }

    /// <summary>タブと同じ見え方にするため、そのサイトに保存された「非表示ルール」を確認用のページにも適用する（無ければ何もしない）</summary>
    private static void ApplyHide(CoreWebView2 core)
    {
        try
        {
            if (!Uri.TryCreate(core.PageUrl(), UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return;
            var rules = HideStore.Get(u.Host.ToLowerInvariant());
            if (rules.Count == 0) return;
            _ = core.ExecuteScriptAsync(HideElementScript.Apply(rules));
        }
        catch (Exception ex) { Program.LogIgnored("WatchService.ApplyHide", ex); }
    }

    private static async Task<string?> ExtractAsync(CoreWebView2 core, string selector)
    {
        try { return ParseExtract(await core.ExecuteScriptAsync(WatchScript.Extract(selector))); }
        catch (Exception ex) { Program.LogIgnored("WatchService.ExtractAsync", ex); return null; }
    }

    /// <summary>Extract / Focus の結果（JSON）から文字を取り出す。見つからなかった・読めなかったときは null</summary>
    public static string? ParseExtract(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind == JsonValueKind.Object
                && r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
                && r.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                return t.GetString() ?? "";
        }
        catch (Exception ex) { Program.LogIgnored("WatchService.ParseExtract", ex); }
        return null;
    }

    // ───────── 結果の反映と通知 ─────────

    /// <summary>
    /// 確認の結果を反映する。値が前と違えば、変わった時刻を記録して通知する。
    /// 最初の確認（まだ基準になる値が無いとき）は、通知せずに基準として覚える。
    /// silent=true は、MiniView の小窓に出ていて本人が見ているときで、値は更新するが通知はしない（変更履歴には、silent でも記録する）
    /// 変更履歴は、正常に取得できて値が変わったとき（と、最初の基準になる値を得たとき）だけ追加する。
    /// 読み込めない・見つからないときは、履歴を増やさない
    /// </summary>
    public static void ApplyResult(string id, string status, string? text, bool silent, WatchShotResult? shot = null)
    {
        var now = WatchStore.Now();
        // 読み込めなかった（error）・場所が見つからなかった（notfound）ときは、少ししてから数回取り直す。
        // notfound も対象にするのは、描画が遅れただけの一時的な失敗や、追加した直後の最初の確認の失敗で、次の確認（最大7日先）まで基準の値が取れないままになるのを防ぐため。
        // MiniView の小窓が開いている項目は、小窓が自分で確認するので、ここでは再試行を予約しない
        bool willRetry = false;
        if ((status == "error" || status == "notfound") && !_liveViews.Contains(id))
        {
            _retry.TryGetValue(id, out var prevRetry);
            if (prevRetry.Count < RetryMax) { _retry[id] = (now + RetryMinutes * 60_000L, prevRetry.Count + 1); willRetry = true; }
            else _retry.Remove(id);   // 数回続けて失敗したら、あとは通常の間隔に任せる
        }
        else _retry.Remove(id);
        // 履歴がまだ無い既存のウォッチは、この確認で LastText / LastChecked が上書きされる前に、保存済みの値を基準として履歴へ入れる
        // （あとで入れると、いま取れた新しい値を「前の値」として登録してしまうため）
        try { if (WatchStore.Get(id) is { } before) WatchHistoryStore.EnsureBaseline(before); }
        catch (Exception ex) { Program.LogIgnored("WatchService.ApplyResult", ex); }

        bool changed = false, lost = false, failed = false;
        string? prev = null;
        string? recordText = null;   // 履歴に残す値（残さないときは null）
        bool found = WatchStore.Update(id, w =>
        {
            w.LastChecked = now;
            if (status == "ok")
            {
                w.Status = "ok";
                w.FailCount = 0;
                w.ErrorCount = 0;
                w.LostNotified = false;
                w.ErrorNotified = false;
                var nt = WatchStore.Limit(text ?? "", w.Selector);
                if (w.TextFormat < WatchStore.CurrentTextFormat)
                {
                    // 値の取り出し方を変えた（画面に表示されている文字だけにした）ので、同じ内容でも文字が違って見える。
                    // 変化とは扱わず、新しい取り出し方の値を基準にし直す
                    w.TextFormat = WatchStore.CurrentTextFormat;
                    if (w.LastText != nt) { w.LastText = nt; recordText = nt; }
                }
                else if (w.LastText == null) { w.LastText = nt; recordText = nt; }
                else if (w.LastText != nt && WatchStore.IsPageSelector(w.Selector) && WatchDiff.IsSameAsLegacy(w.LastText, nt))
                {
                    // 以前の版の形式（先頭＋文字数とハッシュ）で覚えていた値を、新しい形式に置き換えるだけ。ページの内容は変わっていないので、通知も履歴もしない
                    w.LastText = nt;
                }
                else if (w.LastText != nt)
                {
                    prev = w.LastText;
                    w.PrevText = w.LastText;
                    w.LastText = nt;
                    w.LastChanged = now;
                    // 値の更新と履歴は常に行い、通知と未読の印だけを条件で絞る
                    changed = WatchCondition.ShouldNotify(w.Condition, w.ConditionValue, w.ConditionValue2, prev, nt);
                    if (changed) w.Unread = !silent;
                    recordText = nt;
                }
            }
            else
            {
                w.Status = status;
                if (status == "error")
                {
                    w.ErrorCount++;
                    // 続けて読み込めないとき、1回だけ知らせる。MiniView の小窓が見ていて通知できなかった（silent）ときは、
                    // 通知済みにせず、あとの確認で知らせる（回数がちょうど5のときだけ、という条件だと、通り過ぎると二度と知らせられないため）
                    if (w.ErrorCount >= ErrorNotifyAfter && !w.ErrorNotified && !silent && CanNotify(w)) { failed = true; w.ErrorNotified = true; }
                }
                else { w.ErrorCount = 0; w.ErrorNotified = false; }   // 読み込めてはいる（要素が見つからないだけ）
                if (status == "notfound")
                {
                    // 取り直しの途中（まだ再試行が残っている）では数えない。取り直しても見つからなかった確認を、1回として数える
                    if (!willRetry) w.FailCount++;
                    if (!willRetry && w.FailCount >= 3 && !w.LostNotified && !silent && CanNotify(w)) { lost = true; w.LostNotified = true; }   // 3回続けて見つからなかったときに、1回だけ知らせる
                }
            }
        });
        if (found && recordText != null)
        {
            try { WatchHistoryStore.Record(id, recordText, now); }
            catch (Exception ex) { Program.LogIgnored("WatchService.ApplyResult", ex); }   // 履歴の失敗で、通知や値の更新を止めない
        }
        if (!found || silent) return;
        var item = WatchStore.Get(id);
        if (item == null) return;
        if (changed) NotifyChanged(item, prev, shot);
        else if (lost) NotifyLost(item);
        else if (failed) NotifyError(item);
    }

    private static (string Text, Action Run)[] Actions(WatchItem item) => new (string, Action)[]
    {
        ("MiniViewで見る", () => MainWindow.OpenWatchMiniView(item.Id)),
        ("ページを開く", () => MainWindow.OpenWatchPage(item.Url)),
        ("このウォッチを一時停止", () => WatchStore.Update(item.Id, w => w.Enabled = false)),
    };

    /// <summary>個別スヌーズ・おやすみ時間・ウォッチ全体の停止中は通知だけを抑える。取得値と履歴は通常どおり更新する</summary>
    /// <summary>いま通知できるか。できないときに「通知済み」の印を付けると、二度と知らせられなくなる</summary>
    private static bool CanNotify(WatchItem item) => App.Settings.Data.WatchNotify && !IsNotificationSuppressed(item);

    private static bool IsNotificationSuppressed(WatchItem item)
    {
        if (!item.Enabled || item.SnoozeUntil > WatchStore.Now()) return true;
        var cfg = App.Settings.Data;
        if (!cfg.WatchQuietHoursEnabled) return false;
        if (!TimeSpan.TryParseExact(cfg.WatchQuietStart, @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var start)
            || !TimeSpan.TryParseExact(cfg.WatchQuietEnd, @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var end)
            || start < TimeSpan.Zero || start >= TimeSpan.FromDays(1)
            || end < TimeSpan.Zero || end >= TimeSpan.FromDays(1)
            || start == end) return false;
        var now = DateTime.Now.TimeOfDay;
        // 開始 < 終了なら同日内、開始 > 終了なら日付をまたぐ時間帯。
        return start < end ? now >= start && now < end : now >= start || now < end;
    }

    private static void NotifyChanged(WatchItem item, string? prev, WatchShotResult? shot)
    {
        if (!App.Settings.Data.WatchNotify || IsNotificationSuppressed(item)) return;
        // 先頭ではなく、変わったところとその前後だけを見せる（変わったところは太字になる）
        var (before, after) = WatchDiff.Excerpt(prev, item.LastText);
        WatchNotifier.Dispatch(item, WatchNotifyEntry.KindChanged, before, after, Actions(item), shot);   // 設定した通知先へ送り、通知の履歴に残す
    }

    private static void NotifyError(WatchItem item)
    {
        if (!App.Settings.Data.WatchNotify || IsNotificationSuppressed(item)) return;
        WatchNotifier.Dispatch(item, WatchNotifyEntry.KindError, "", "", Actions(item));
    }

    private static void NotifyLost(WatchItem item)
    {
        if (!App.Settings.Data.WatchNotify || IsNotificationSuppressed(item)) return;
        WatchNotifier.Dispatch(item, WatchNotifyEntry.KindLost, "", "", Actions(item));
    }
}
