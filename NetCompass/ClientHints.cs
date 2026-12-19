using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// ユーザーエージェントを Chrome / Edge 以外（Firefox・Safari・iPhone・IE など）に変えたとき、
/// Chromium だけが持つ「クライアントヒント」（sec-ch-ua ヘッダーと navigator.userAgentData）を隠して、名乗りと食い違わないようにする。
/// ・navigator.userAgentData は、ページの読み込み前に取り除く（確実）
/// ・sec-ch-ua 系のヘッダーは、送信前に外す（WebView2 が見せてくれる範囲での、できる範囲の対応）
/// </summary>
internal static class ClientHints
{
    private sealed class State
    {
        public volatile bool Strip;
        public bool HeaderHooked;
        public string? ScriptId;
        public int Version;
    }

    private static readonly ConditionalWeakTable<CoreWebView2, State> States = new();

    private static readonly string[] Headers =
    {
        "sec-ch-ua", "sec-ch-ua-mobile", "sec-ch-ua-platform", "sec-ch-ua-platform-version", "sec-ch-ua-full-version",
        "sec-ch-ua-full-version-list", "sec-ch-ua-arch", "sec-ch-ua-bitness", "sec-ch-ua-model", "sec-ch-ua-wow64", "sec-ch-ua-form-factors",
    };

    private const string Script =
        "try{delete Navigator.prototype.userAgentData;}catch(e){}" +
        "try{if('userAgentData' in navigator)Object.defineProperty(Navigator.prototype,'userAgentData',{get:function(){return undefined;},configurable:true});}catch(e){}";

    /// <summary>名乗る文字列に Chrome/ が無ければ（Chromium ではない名乗りなら）クライアントヒントを隠す。何度呼んでもよい</summary>
    public static void Apply(CoreWebView2 core, string? userAgent)
    {
        try
        {
            bool strip = !string.IsNullOrEmpty(userAgent) && !userAgent.Contains("Chrome/", StringComparison.OrdinalIgnoreCase);
            var st = States.GetValue(core, _ => new State());
            if (st.Strip == strip && st.Version > 0 && (st.ScriptId != null) == strip) return;
            st.Strip = strip;
            int ver = ++st.Version;

            if (strip && !st.HeaderHooked)
            {
                st.HeaderHooked = true;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) =>
                {
                    if (!st.Strip) return;
                    try { foreach (var h in Headers) e.Request.Headers.RemoveHeader(h); }
                    catch (Exception ex) { Program.LogIgnored("ClientHints.Header", ex); }
                };
            }
            _ = SyncScriptAsync(core, st, ver);
        }
        catch (Exception ex) { Program.LogIgnored("ClientHints.Apply", ex); }
    }

    private static async Task SyncScriptAsync(CoreWebView2 core, State st, int ver)
    {
        try
        {
            if (st.Strip)
            {
                if (st.ScriptId != null) return;
                var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(Script);
                // 待っている間に設定が変わっていたら、いま付けたものはすぐ外す
                if (!st.Strip || st.ScriptId != null) { core.RemoveScriptToExecuteOnDocumentCreated(id); return; }
                st.ScriptId = id;
            }
            else if (st.ScriptId != null)
            {
                var id = st.ScriptId;
                st.ScriptId = null;
                core.RemoveScriptToExecuteOnDocumentCreated(id);
            }
        }
        catch (Exception ex) { Program.LogIgnored("ClientHints.SyncScript", ex); }
    }
}
