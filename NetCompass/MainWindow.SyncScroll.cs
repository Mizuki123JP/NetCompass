using System.Windows;
using System.Windows.Media;

namespace NetCompass;

/// <summary>
/// 分割表示の同期スクロール。片方でスクロールした量（ピクセル）を、もう片方にも同じだけ適用する。
/// ページ側で「自分で動かした分」と「ユーザーが動かした分」を分けて数えるので、動かし返し（無限ループ）は起きない
/// </summary>
public partial class MainWindow
{
    private bool _syncOn, _syncBusy, _syncRunning;
    private int _syncSession;
    private BrowserTab? _syncA, _syncB;
    private double _toA, _toB;   // 次の回で、それぞれに適用する量

    // ページ全体がスクロールできないサイトは、画面の大半を占めるスクロール領域を使う
    private const string SyncFind = """
        if (document.readyState === 'loading' || !document.body) return null;
        let el = document.scrollingElement || document.documentElement;
        const hidden = [el, document.body].some(e => /hidden|clip/.test(getComputedStyle(e).overflowY));
        if (hidden || el.scrollHeight - el.clientHeight < 2) {
          let best = window.__ncSyncEl;
          if (!best || !best.isConnected || best.scrollHeight - best.clientHeight < 2) {
            let area = innerWidth * innerHeight * 0.3; best = null;
            for (const e of document.body.querySelectorAll('*')) {
              if (e.scrollHeight - e.clientHeight < 2 || e.clientWidth * e.clientHeight <= area) continue;
              if (!/auto|scroll/.test(getComputedStyle(e).overflowY)) continue;
              best = e; area = e.clientWidth * e.clientHeight;
            }
            window.__ncSyncEl = best;
          }
          if (best) el = best; else if (hidden) return 0;
        }
        """;

    // ユーザーが動かした量を返し、add の分をなめらかに（1フレームごとに残りの一部ずつ）動かす。
    // pos は端を越えた分も覚えておく位置。長さが違うページで端に着いても、戻したときに対応がずれない
    private static string SyncScript(int session, double add) => "(() => {" + SyncFind + """
        let s = window.__ncSync;
        if (!s || s.id !== SESSION || s.el !== el)
          s = window.__ncSync = { id: SESSION, el, last: el.scrollTop, pos: el.scrollTop, user: 0, raf: 0 };
        const limit = () => Math.max(0, el.scrollHeight - el.clientHeight);
        const take = () => {
          const d = el.scrollTop - s.last;
          if (Math.abs(d) >= 1) { s.user += d; s.pos = s.last = el.scrollTop; }
        };
        take();
        const add = ADD;
        if (add) {
          s.pos += add;
          const step = () => {
            s.raf = 0;
            take();
            const rest = Math.min(limit(), Math.max(0, s.pos)) - el.scrollTop;
            if (Math.abs(rest) < 1) return;
            const before = el.scrollTop;
            const move = Math.abs(rest) <= 2 ? rest : Math.sign(rest) * Math.max(2, Math.abs(rest) * 0.5);
            el.scrollTo({ top: before + move, behavior: 'instant' });
            s.last = el.scrollTop;
            if (s.last !== before) s.raf = requestAnimationFrame(step);
          };
          if (!s.raf) step();
        }
        const user = s.user; s.user = 0;
        return user;
        })()
        """.Replace("SESSION", session.ToString()).Replace("ADD", add.ToString("R", System.Globalization.CultureInfo.InvariantCulture));

    private void SyncScroll_Click(object s, RoutedEventArgs e)
    {
        _syncOn = !_syncOn;
        UpdateSyncScroll();
        StatusText.Text = _syncOn ? "同期スクロールを有効にしました" : "同期スクロールを無効にしました";
    }

    /// <summary>ボタンの表示と、監視の開始・停止（配置が変わるたびに呼ぶ）</summary>
    private void UpdateSyncScroll()
    {
        bool split = _splitA != null && _splitB != null && _current != null && InSplit(_current);
        SyncScrollButton.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        SyncScrollButton.Content = _syncOn ? "⇅ 同期 ON" : "⇅ 同期 OFF";
        SyncScrollButton.FontWeight = _syncOn ? FontWeights.Bold : FontWeights.Normal;
        SyncScrollMenu.IsEnabled = split;
        SyncScrollMenu.IsChecked = _syncOn;
        bool run = split && _syncOn;
        if (run == _syncRunning) return;
        _syncRunning = run;
        if (run)
        {
            _syncSession++;
            _syncA = _syncB = null;
            CompositionTarget.Rendering += SyncFrame;   // 画面の描き替えに合わせて調べる（一定間隔のタイマーより滑らか）
        }
        else CompositionTarget.Rendering -= SyncFrame;
    }

    private void SyncFrame(object? s, EventArgs e)
    {
        if (!_syncBusy) AsyncHandler.Run(SyncTickAsync, "MainWindow.SyncScroll");
    }

    private async Task SyncTickAsync()
    {
        if (_syncBusy || _splitA is not { } a || _splitB is not { } b) return;
        _syncBusy = true;
        try
        {
            if (a != _syncA || b != _syncB) { _syncA = a; _syncB = b; _toA = _toB = 0; _syncSession++; }
            double addA = _toA, addB = _toB;
            _toA = _toB = 0;
            var runA = SyncRunAsync(a, SyncScript(_syncSession, addA));   // 2つは同時に実行する
            var runB = SyncRunAsync(b, SyncScript(_syncSession, addB));
            _toB = await runA;
            _toA = await runB;
        }
        finally { _syncBusy = false; }
    }

    private static async Task<double> SyncRunAsync(BrowserTab tab, string script)
    {
        try
        {
            if (!tab.IsSleeping && !tab.ShowingPortal && tab.WebView.CoreWebView2 is { } core)
            {
                var run = core.ExecuteScriptAsync(script);
                if (await Task.WhenAny(run, Task.Delay(500)) == run   // 応答しないページは、今回は飛ばす
                    && double.TryParse(await run, System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.SyncScroll.Script", ex); }
        return 0;
    }
}
