using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// タブのナビゲーションロック：ロックしたタブでリンクをクリックすると、そのタブは移動せず、新しいタブで開く。
/// ページ側では window.open に置き換えるだけなので、開く処理はふつうの「新しいウィンドウ」と同じ道を通る
/// </summary>
public partial class MainWindow
{
    // ページ自身がクリックを処理したとき（preventDefault 済み）は何もしない。
    // 対象外：ページ内の見出しへの移動、ダウンロード、http / https 以外、Ctrl などを押したクリック
    private const string NavLockScript = """
        window.addEventListener('click', function (e) {
          if (!window.__ncNavLock || e.defaultPrevented || e.button !== 0 || e.ctrlKey || e.shiftKey || e.altKey || e.metaKey) return;
          var a = e.composedPath().find(function (n) { return n.tagName === 'A' || n.tagName === 'AREA'; });
          if (!a || typeof a.href !== 'string' || !/^https?:/i.test(a.href) || a.hasAttribute('download')) return;
          if (a.href.indexOf('#') >= 0 && a.href.split('#')[0] === location.href.split('#')[0]) return;
          e.preventDefault();
          window.open(a.href, '_blank', 'noopener');
        }, false);
        // ページが click の伝わりを止める（stopPropagation）と、上の処理には届かず、そのタブで移動してしまう。その保険として、
        // 「リンクのクリックによる、別のページへの移動」が始まる所でも止めて、新しいタブで開く（Navigation API。無い環境では何もしない）。
        // ページ自身が preventDefault した（移動が起きない）クリックや、ページ自身のスクリプトによる移動（userInitiated が false）、
        // フォームの送信・ダウンロード・ページ内の移動・戻る進む・再読み込みは、上の処理と同じく対象外
        try {
          if (window.navigation && typeof window.navigation.addEventListener === 'function') {
            window.navigation.addEventListener('navigate', function (e) {
              if (!window.__ncNavLock || !e.cancelable || !e.userInitiated || e.navigationType !== 'push') return;
              if (e.hashChange || e.formData || e.downloadRequest !== null) return;
              var d = e.destination;
              if (!d || d.sameDocument || !/^https?:/i.test(d.url)) return;
              e.preventDefault();
              window.open(d.url, '_blank', 'noopener');
            });
          }
        } catch (err) { }
        """;

    private async Task HookNavLockAsync(CoreWebView2 core)
    {
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(NavLockScript); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.NavLock.Hook", ex); }
    }

    /// <summary>いまのページに、ロックのオン／オフを伝える</summary>
    private static void ApplyNavLock(BrowserTab tab, CoreWebView2 core)
    {
        try { _ = core.ExecuteScriptAsync("window.__ncNavLock = " + (tab.IsNavLocked ? "true" : "false") + ";"); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.NavLock.Apply", ex); }
    }

    private void ToggleNavLock(BrowserTab tab)
    {
        tab.IsNavLocked = !tab.IsNavLocked;
        if (tab.WebView.CoreWebView2 is { } core) ApplyNavLock(tab, core);   // 休止中のタブは、再開して読み込んだときに伝わる
        StatusText.Text = tab.IsNavLocked ? "このタブをロックしました（リンクは新しいタブで開きます）" : "タブのロックを解除しました";
        SaveSession();
    }

    private void TabNavLock_Click(object s, RoutedEventArgs e)
    {
        if (TabFromMenu(s) is { } tab) ToggleNavLock(tab);
    }
}
