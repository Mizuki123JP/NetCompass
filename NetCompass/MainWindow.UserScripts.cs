using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    /// <summary>
    /// このページに合うユーザースクリプトを実行する。
    /// startOnly=true なら @run-at document-start のものだけ（ContentLoading 時）、false ならすべて（DOMContentLoaded 時。実行済みのものは二重に動かない）
    /// </summary>
    private void ApplyUserScripts(CoreWebView2 core, bool startOnly, bool cleanupStale = false) => AsyncHandler.Run(async () =>
    {
        try
        {
            if (App.SafeMode) return;
            var url = core.PageUrl();
            if (cleanupStale)
            {
                // SPA の URL が変わったときだけ、適用対象から外れたスクリプトのメニュー・実行済み印を片付ける。
                // 通常のページ遷移では JavaScript の実行環境自体が作り直されるため、追加の処理は行わない。
                var keep = UserScripts.ApplicableFiles(url);
                var keepJson = System.Text.Json.JsonSerializer.Serialize(keep);
                await core.ExecuteScriptAsync("(function(k){var g=window.__ncUS;if(!g)return;Object.keys(g).forEach(function(id){if(k.indexOf(id)<0)delete g[id]})})(" + keepJson + ")");
                if (core.PageUrl() != url) return;
            }
            if (!UserScripts.HasEnabled()) return;
            foreach (var js in await UserScripts.BuildAsync(url, startOnly))
            {
                if (core.PageUrl() != url) return;   // 待っている間に別のページへ移ったら、やめる
                await core.ExecuteScriptAsync(js);
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.ApplyUserScripts", ex); }
    }, "MainWindow.ApplyUserScripts");
}
