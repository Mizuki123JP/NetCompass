using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 休止タブ ─────────
    // 休止 = WebView2 を破棄して、ブラウザー側のプロセスとメモリを手放す。URL・タイトル・アイコンだけ残し、
    // 選んだときに読み込み直す（スクロール位置・入力途中の内容・動画の再生位置は戻らない）。
    // 休止中のタブの WebView は、まだ初期化していない空の WebView2（CoreWebView2 が null）。
    // 既存の処理は CoreWebView2 が null のときを想定して書かれているので、そのまま動く

    /// <summary>そのタブのURL。休止中・再開中は、ページがまだ無いので PendingUrl を使う</summary>
    private static string? TabUrl(BrowserTab tab)
    {
        if (tab.ShowingStealthStart) return null;   // 案内ページはURLを持たない（アドレス欄は空）
        if (tab.ShowingPortal) return tab.InternalPage is { } page ? "netcompass://" + page : PortalPage.Marker;   // 自作ポータル（実体は NavigateToString で出している）
        if (tab.ErrorUrl != null) return tab.ErrorUrl;
        string? src;
        try { src = tab.WebView.CoreWebView2?.PageUrl(); }
        catch (InvalidOperationException) { return tab.PendingUrl ?? tab.LastKnownUrl; }   // 異常終了・破棄のあと
        if (!string.IsNullOrEmpty(src) && src != "about:blank") return tab.LastKnownUrl = src;
        return tab.PendingUrl ?? src;
    }

    /// <summary>最初から休止状態のタブを末尾に足す（前回のタブの復元用。WebView2 は作らない）</summary>
    private void AddSleepingTab(string url, string? title)
    {
        var tab = new BrowserTab(new Microsoft.Web.WebView2.Wpf.WebView2 { Visibility = Visibility.Collapsed })
        {
            IsStealth = IsStealth,
            IsSleeping = true,
            PendingUrl = url,
            Title = string.IsNullOrWhiteSpace(title) ? UrlHelper.ToDisplay(url) : title,
            Favicon = SiteIcons.Get(url),   // 前に見たときに保存したサイトのアイコン（無ければ空）
        };
        _tabs.Add(tab);
    }

    /// <summary>
    /// タブを休止する。休止できたら true。
    /// 休止の直前にスクロール位置やフォーム入力（設定がオンの場合、パスワード等は除外）を保存する。
    /// auto=true（自動）のときは、保護されたタブ・読み込み中・音を出しているタブは休止しない
    /// </summary>
    private async Task<bool> TrySleepAsync(BrowserTab tab, bool auto)
    {
        if (IsStealth) return false;   // 休止すると InPrivate の状態（ログインなど）が失われるので、Stealth は休止しない
        if (tab.IsSleeping || tab.Initializing || tab.Sleeping) return false;
        if (tab == _current || tab == _htmlFsTab || tab.OpenedByScript || InSplit(tab)) return false;   // 表示中・動画の全画面・開いた元と繋がっているタブ
        var core = tab.WebView.CoreWebView2;
        if (core == null) return false;
        try { if (core.IsSuspended) core.Resume(); } catch (Exception ignoredExSus) { Program.LogIgnored("MainWindow.Sleep.TrySleepAsync.Resume", ignoredExSus); }   // 一時停止中だと、状態を取るスクリプトが動かない
        var url = TabUrl(tab);
        if (string.IsNullOrEmpty(url) || url == "about:blank" || url.StartsWith("data:")) return false;
        // WebView2 を破棄するとダウンロードも途切れるので、ダウンロード中は休止しない
        if (HasActiveDownload(tab)) return false;   // このタブが始めたダウンロードが続いている間は休止しない（時間の長さは問わない）
        if (auto)
        {
            var origin = SiteStore.OriginOf(url);
            if (SiteStore.PreventsAutoSleep(origin)) return false;   // サイト単位で自動休止を除外（手動休止は対象外）
            if (AllowsNotifications(origin)) return false;   // 休止すると通知が届かなくなる
            if (tab.IsProtected || tab.IsLoading || tab.AutoRefreshSeconds > 0) return false;   // 自動更新中のタブは、自動では休止しない
            // 休止すると WebView2 の「戻る・進む」の履歴は失われる。「戻る」側は URL とタイトルの一覧として控える（MainWindow.SleepHistory.cs）が、
            // 「進む」側は控えられないので、進む履歴のあるタブは自動では休止しない（手動の休止は従来どおり）。
            // 「履歴を保存する」がオフで、戻る履歴も控えないときは、これまでどおり、戻る履歴のあるタブも休止しない
            try { if (core.CanGoForward || (core.CanGoBack && !App.Settings.Data.SaveHistory)) return false; } catch (Exception ignoredEx1h) { Program.LogIgnored("MainWindow.Sleep.TrySleepAsync", ignoredEx1h); }
            try { if (core.IsDocumentPlayingAudio) return false; } catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.Sleep.TrySleepAsync", ignoredEx1); }
        }

        tab.Sleeping = true;
        var lastActive = tab.LastActive;   // 待っている間に選ばれた（入力したかもしれない）かを、あとで確かめる
        string? capturedState = null;
        List<SavedHistoryEntry>? capturedBack = null;   // 休止前の「戻る」側の履歴（MainWindow.SleepHistory.cs）
        var urlAtCapture = url;   // 状態を取得し始めた時点の URL（取得の間に別ページへ移っていないかを確かめるため）
        try
        {
            var cfg = App.Settings.Data;
            // 自動の休止は、入力途中の内容（書きかけの文章・未送信のフォームなど）があるタブでは行わない。
            // 休止は WebView2 を破棄するので、ページ側の確認（beforeunload）も出ず、そのまま消えてしまうため。
            // 調べられなかったとき（応答しないページなど）も、休止しない
            if (auto && !tab.ShowingPortal && !tab.ShowingStealthStart && tab.ErrorUrl == null)
            {
                if (await MayHaveUnsavedInputAsync(tab, core)) return false;
            }
            // 戻る側の履歴は、状態の取得と並べて始める（待ち時間が足し算にならないように）。履歴を保存しない設定のときは控えない
            Task<List<SavedHistoryEntry>?>? backTask = null;
            if (cfg.SaveHistory && !tab.ShowingPortal && !tab.ShowingStealthStart)
                backTask = CaptureBackHistoryAsync(core);
            if (cfg.RestoreSleepState && !tab.ShowingPortal && !tab.ShowingStealthStart && tab.ErrorUrl == null)
            {
                try
                {
                    var script = TabStateScript.BuildCaptureScript(cfg.RestoreSleepForms);
                    var exec = core.ExecuteScriptAsync(script);
                    if (await Task.WhenAny(exec, Task.Delay(800)) == exec)
                        capturedState = TabStateScript.UnwrapResult(await exec);
                }
                catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.Sleep.TrySleepAsync", ignoredEx2); /* スクリプト実行に失敗しても休止自体は続行する */ }
            }

            if (backTask != null) capturedBack = await backTask;   // 履歴の取得には時間の上限がある（取れなければ null）

            // 状態取得の間にユーザーがタブを選んだ・閉じた・分割したなどの場合は休止を中止する
            if (!_tabs.Contains(tab) || tab.IsSleeping || tab.Initializing) return false;
            if (tab == _current || tab == _htmlFsTab || tab.OpenedByScript || InSplit(tab)) return false;
            if (tab.WebView.CoreWebView2 != core) return false;
            // 待っている間にダウンロード・読み込み・再生が始まった、保護されたなどの場合も中止する
            if (tab.LastActive != lastActive || HasActiveDownload(tab)) return false;
            if (auto)
            {
                if (tab.IsProtected || tab.IsLoading || tab.AutoRefreshSeconds > 0) return false;
                var originNow = SiteStore.OriginOf(TabUrl(tab) ?? "");
                if (SiteStore.PreventsAutoSleep(originNow) || AllowsNotifications(originNow)) return false;
                try { if (core.IsDocumentPlayingAudio || core.CanGoForward) return false; }
                catch (Exception ex) { Program.LogIgnored("MainWindow.Sleep.TrySleepAsync.Recheck", ex); return false; }
            }
            url = TabUrl(tab);
            if (string.IsNullOrEmpty(url) || url == "about:blank" || url.StartsWith("data:")) return false;
            // 状態を取得している間にページが移っていたら、取得した状態は前のページのもの。今の URL と組にして保存すると、
            // 復帰時に別のページへ誤って復元してしまうので、状態は捨てる（休止自体は続ける）
            if (capturedState != null && url != urlAtCapture) capturedState = null;
            if (url != urlAtCapture) capturedBack = null;   // 履歴も同じ。取得したときと別のページになっていたら、組み合わせが合わないので控えない

            var old = tab.WebView;
            tab.IsPlayingAudio = false;   // 休止すると音は止まる（ミュートの設定は残す）
            tab.SavedZoom = old.ZoomFactor;
            tab.ProgrammaticZoom = null;   // 古い WebView2 向けの印は、新しいものに持ち越さない
            tab.SavedStateJson = capturedState;
            tab.SavedStateUrl = capturedState != null ? url : null;
            if (capturedBack != null) tab.SavedBackHistory = MergeBackHistory(tab.SavedBackHistory, capturedBack);   // これまでの分（古い）の後ろに足す
            ContentHost.Children.Remove(old);
            old.Dispose();
            tab.ReplaceWebView(new Microsoft.Web.WebView2.Wpf.WebView2 { Visibility = Visibility.Collapsed });
            tab.PendingUrl = url;
            tab.ErrorUrl = null;
            tab.NavigatingToError = false;
            tab.IsLoading = false; tab.Finishing = false;
            tab.Progress = 0; tab.Target = 0; tab.BarOpacity = 0; KickProgress();
            tab.IsSleeping = true;
            SaveSession();
            return true;
        }
        finally { tab.Sleeping = false; }
    }

    /// <summary>休止前に保存しておいたスクロール位置・フォーム入力をページに復元する（1回限り）</summary>
    private static async Task RestoreTabStateAsync(BrowserTab tab, CoreWebView2 core)
    {
        var json = tab.SavedStateJson;
        var savedUrl = tab.SavedStateUrl;
        tab.SavedStateJson = null;
        tab.SavedStateUrl = null;
        if (string.IsNullOrEmpty(json) || !App.Settings.Data.RestoreSleepState) return;
        if (tab.ShowingPortal || tab.ShowingStealthStart || tab.ErrorUrl != null) return;
        if (!TabStateScript.IsSamePage(savedUrl, core.PageUrl())) return;
        try
        {
            var script = TabStateScript.BuildRestoreScript(json, App.Settings.Data.RestoreSleepForms);
            await core.ExecuteScriptAsync(script);
        }
        catch (Exception ignoredEx3) { Program.LogIgnored("MainWindow.Sleep.RestoreTabStateAsync", ignoredEx3); }
    }

    /// <summary>休止中のタブを再開する（WebView2 を作り直して、URL を読み込む）</summary>
    private async Task WakeAsync(BrowserTab tab, bool retried = false)
    {
        if (!tab.IsSleeping) return;
        tab.IsSleeping = false;   // 再開の最中に、選び直しなどで二重に呼ばれないよう先に外す（失敗したら下で戻す）
        var wv = tab.WebView;
        var zoomBeforeWake = tab.SavedZoom;   // 準備の途中で消費されるので、失敗したときのために控えておく
        try
        {
            wv.Visibility = Visibility.Collapsed;
            if (!ContentHost.Children.Contains(wv)) ContentHost.Children.Add(wv);
            var init = InitTabAsync(tab, tab.PendingUrl ?? "", null);   // WebView2 の準備を始める
            wv.Visibility = ShouldShow(tab) ? Visibility.Visible : Visibility.Collapsed;
            await init;
        }
        catch (Exception ignoredEx4)
        {
            Program.LogIgnored("MainWindow.Sleep.WakeAsync", ignoredEx4);   // 再開している間にタブが閉じられたなど
            RevertFailedWake(tab, wv, zoomBeforeWake);
            // WebView2 の作成が中断された（E_ABORT）ときは、表示中のタブなら少し待って1回だけやり直す
            if (!retried && ignoredEx4.HResult == unchecked((int)0x80004004))
            {
                await Task.Delay(300);
                if (!_windowClosed && _tabs.Contains(tab) && tab == _current && tab.IsSleeping) await WakeAsync(tab, true);
            }
        }
    }

    /// <summary>
    /// 再開に失敗したタブを、休止中の状態に戻す（選び直すと、もう一度再開を試せるように）。
    /// 失敗した WebView2 は半端な状態なので、休止するときと同じく破棄して、新しい空のものに替える
    /// </summary>
    private void RevertFailedWake(BrowserTab tab, Microsoft.Web.WebView2.Wpf.WebView2 failed, double zoomBeforeWake)
    {
        // 再開している間にタブが閉じられた・別の状態になった場合は、何もしない
        if (!_tabs.Contains(tab) || tab.IsSleeping || !ReferenceEquals(tab.WebView, failed)) return;
        try
        {
            ContentHost.Children.Remove(failed);
            failed.Dispose();
        }
        catch (Exception ignoredEx4b) { Program.LogIgnored("MainWindow.Sleep.RevertFailedWake", ignoredEx4b); }
        tab.ReplaceWebView(new Microsoft.Web.WebView2.Wpf.WebView2 { Visibility = Visibility.Collapsed });
        tab.SavedZoom = zoomBeforeWake;   // 休止前の拡大率を、次の再開に引き継ぐ
        tab.IsLoading = false; tab.Finishing = false;
        tab.Progress = 0; tab.Target = 0; tab.BarOpacity = 0; KickProgress();
        tab.IsSleeping = true;
        if (tab == _current) StatusText.Text = "タブを再開できませんでした。もう一度選ぶと再試行します";
        SaveSession();
    }

    /// <summary>しばらく使っていないタブを休止する（1分ごとに呼ばれる）</summary>
    private bool _autoSleepRunning;

    private void AutoSleepTick() => AsyncHandler.Run(async () =>
    {
        if (_windowClosed) { _sleepTimer.Stop(); return; }   // 閉じたウィンドウのタブは触らない
        if (_autoSleepRunning) return;   // 前回の処理が終わっていなければ重ねない
        var cfg = App.Settings.Data;
        if (IsStealth || !cfg.SleepTabs) return;
        _autoSleepRunning = true;
        try
        {
            var limit = DateTime.UtcNow - TimeSpan.FromMinutes(cfg.SleepAfterMinutes);
            foreach (var t in _tabs.ToList())
            {
                if (t.LastActive >= limit) continue;
                try { await TrySleepAsync(t, auto: true); }
                catch (Exception ex) { Program.LogIgnored("MainWindow.Sleep.AutoSleepTick", ex); }   // 1つのタブの失敗で、残りを止めない
            }
        }
        finally { _autoSleepRunning = false; }
    }, "MainWindow.AutoSleepTick");
}
