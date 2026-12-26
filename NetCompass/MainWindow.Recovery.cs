using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    private static bool _browserExitNotified;
    private static readonly HashSet<BrowserTab> _failureDialogs = new();

    /// <summary>WebView2 の異常終了・応答なしを受けて、再起動や再読み込みを案内する（MiniView に出したタブも対象）</summary>
    private void WatchProcessFailure(BrowserTab tab, CoreWebView2 core, object token)
    {
        {
            EventHandler<CoreWebView2ProcessFailedEventArgs> onEvent = (_, e) =>
        {
            if (tab.WireToken != token) return;
            var kind = e.ProcessFailedKind;
            // イベントの中でダイアログを開くと WebView2 が再入するので、後で開く
            Dispatcher.BeginInvoke(new Action(() => HandleProcessFailure(tab, core, kind)));
        };
            core.ProcessFailed += onEvent;
            tab.Unwire.Add(() => core.ProcessFailed -= onEvent);
        }
    }

    private void HandleProcessFailure(BrowserTab tab, CoreWebView2 core, CoreWebView2ProcessFailedKind kind)
    {
        try
        {
            if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
            {
                if (_browserExitNotified) return;   // 全タブから通知が来るので、案内は1回だけ
                _browserExitNotified = true;
                if (RetroMessage.Ask("ブラウザーの部品（WebView2）が異常終了し、開いているタブが使えなくなりました。\nNetCompass を再起動しますか？")
                    && !App.RestartApp())
                    RetroMessage.Ask("再起動できませんでした。NetCompass を終了して、起動し直してください。", confirm: false);
                return;
            }
            bool hung = kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive;
            if (!hung && kind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;   // GPU などは WebView2 が自動で立て直す
            if (!_failureDialogs.Add(tab)) return;
            try
            {
                var msg = (hung ? "ページが応答していません。" : "ページの表示が異常終了しました。") + "再読み込みしますか？\n\n" + tab.Title;
                if (RetroMessage.Ask(msg))
                    core.Reload();
            }
            finally { _failureDialogs.Remove(tab); }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.ProcessFailed", ex); }
    }

    /// <summary>iframe を控える（自動休止の前に、別サイトの iframe の入力も調べるため）</summary>
    private static void TrackFrame(BrowserTab tab, CoreWebView2 core, CoreWebView2Frame frame)
    {
        tab.Frames.Add((core, frame));
        frame.Destroyed += OnTrackedFrameDestroyed(tab, frame);
    }

    // ウィンドウを参照しない形にしておく（タブを移しても、前のウィンドウが残らないように）
    private static EventHandler<object> OnTrackedFrameDestroyed(BrowserTab tab, CoreWebView2Frame frame)
        => (_, _) => tab.Frames.RemoveAll(f => f.Frame == frame);

    /// <summary>入力途中の内容があるか。時間切れや失敗で調べられないときも true（休止を見送る）</summary>
    private static async Task<bool> MayHaveUnsavedInputAsync(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            var runs = new List<Task<string>> { core.ExecuteScriptAsync(TabStateScript.HasUnsavedInputScript) };
            foreach (var f in tab.Frames.Where(f => f.Core == core).ToList())
                runs.Add(f.Frame.ExecuteScriptAsync(TabStateScript.HasUnsavedInputScript));
            var all = Task.WhenAll(runs);
            if (await Task.WhenAny(all, Task.Delay(800)) != all) return true;
            return (await all).Contains("true");
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Sleep.Dirty", ex); return true; }
    }
}
