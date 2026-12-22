using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 裏のタブの一時停止・低メモリ指定（v1.10.1） ─────────
    // 休止（MainWindow.Sleep.cs）は WebView2 ごと破棄するので、スクロール位置などが戻らないことがある。
    // その手前の段階として、しばらく使っていない裏のタブを WebView2 の「一時停止」にする。
    // ページ・履歴・入力途中の内容はそのまま残り、CPU とメモリだけを手放す。表示すると自動で元に戻る。
    // あわせて、表示していない WebView2 には「低メモリ」を指定する（表示したら通常に戻す）

    /// <summary>この時間より長く使っていない裏のタブを一時停止する</summary>
    private static readonly TimeSpan SuspendAfter = TimeSpan.FromMinutes(5);

    private bool _autoSuspendRunning;

    /// <summary>
    /// 各タブの WebView2 に、表示中なら通常・裏なら低メモリを指定し、表示するタブの一時停止を解く。
    /// 古い WebView2 ランタイムで使えないときは、何もしない
    /// </summary>
    private void UpdateTabResourceState()
    {
        foreach (var t in _tabs.ToList())
        {
            var core = t.WebView.CoreWebView2;
            if (core == null) continue;
            try
            {
                bool visible = t.WebView.IsVisible;
                core.MemoryUsageTargetLevel = visible
                    ? CoreWebView2MemoryUsageTargetLevel.Normal
                    : CoreWebView2MemoryUsageTargetLevel.Low;
                if (visible && core.IsSuspended) core.Resume();
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.Suspend.UpdateTabResourceState", ex); }
        }
    }

    /// <summary>裏のタブを一時停止できるか試す。停止できたら true</summary>
    private async Task<bool> TrySuspendAsync(BrowserTab tab)
    {
        if (tab.IsSleeping || tab.Initializing || tab.Sleeping) return false;
        if (tab == _current || tab == _htmlFsTab || tab.OpenedByScript || InSplit(tab) || tab.MiniViewReturn != null) return false;
        var wv = tab.WebView;
        var core = wv.CoreWebView2;
        if (core == null || wv.IsVisible) return false;   // 表示中は一時停止できない
        if (tab.IsLoading || tab.AutoRefreshSeconds > 0 || HasActiveDownload(tab)) return false;
        try
        {
            if (core.IsSuspended || core.IsDocumentPlayingAudio) return false;
            var url = TabUrl(tab);
            if (!string.IsNullOrEmpty(url) && SiteStore.PreventsAutoSleep(SiteStore.OriginOf(url))) return false;   // サイト単位で除外している場合は、休止と同じく一時停止もしない
            if (!string.IsNullOrEmpty(url) && AllowsNotifications(SiteStore.OriginOf(url))) return false;   // 止めると通知が届かなくなる
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            return await core.TrySuspendAsync();
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.Suspend.TrySuspendAsync", ex);   // 待っている間に表示された・破棄されたなど
            return false;
        }
    }

    /// <summary>しばらく使っていない裏のタブを一時停止する（1分ごとに呼ばれる）</summary>
    private void AutoSuspendTick() => AsyncHandler.Run(async () =>
    {
        if (_windowClosed || _autoSuspendRunning) return;
        _autoSuspendRunning = true;
        try
        {
            UpdateTabResourceState();   // あとから準備できた裏のタブにも低メモリを指定する
            var limit = DateTime.UtcNow - SuspendAfter;
            foreach (var t in _tabs.ToList())
            {
                if (t.LastActive >= limit) continue;
                await TrySuspendAsync(t);   // 例外は中で処理する。1つの失敗で残りを止めない
            }
        }
        finally { _autoSuspendRunning = false; }
    }, "MainWindow.AutoSuspendTick");
}
