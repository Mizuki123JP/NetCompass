using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// メモ・ハイライト・リーダーモード・要素の非表示とウォッチの場所選びを動かす、ページから隔離した JavaScript の実行環境（DevTools の isolated world）。
/// DOM はページと共有するが、変数や組み込み関数は別なので、ページのスクリプトは中身を読めず、
/// 通知の関数 __ncPost も呼べない。
/// </summary>
internal static class IsoWorld
{
    private const string World = "NetCompass";
    private const string Binding = "__ncPost";

    // ページにフォーカスがあるときの Alt+H（最初から入れておく）
    private const string Preload =
        "(function(){if(window!==window.top)return;"
        + "window.addEventListener('keydown',function(e){"
        + "if(e.isTrusted&&e.altKey&&!e.ctrlKey&&!e.shiftKey&&!e.metaKey&&e.code==='KeyH'&&!e.repeat){"
        + "var a=document.activeElement;"
        + "if(a&&(a.isContentEditable||/^(INPUT|TEXTAREA|SELECT)$/.test(a.tagName||'')))return;"
        + "e.preventDefault();e.stopPropagation();"
        + "try{window.__ncPost(JSON.stringify({t:'hlKey',src:location.href}));}catch(_){}}},true);})();";

    private sealed class State
    {
        public Action<string>? OnMessage;
        public Task Ready = Task.CompletedTask;
        public Task<int>? Context;   // いまの文書の実行環境
        public int ContextId;
    }

    private static readonly ConditionalWeakTable<CoreWebView2, State> States = new();

    public static void Init(CoreWebView2 core, Action<string> onMessage)
    {
        // 2回目以降（タブを別のウィンドウに移したとき）は、通知先だけを新しいウィンドウの処理に差し替える
        if (States.TryGetValue(core, out var old)) { old.OnMessage = onMessage; return; }
        var st = new State { OnMessage = onMessage };
        States.Add(core, st);
        st.Ready = SetupAsync(core, st);
    }

    private static async Task SetupAsync(CoreWebView2 core, State st)
    {
        try
        {
            core.GetDevToolsProtocolEventReceiver("Runtime.bindingCalled").DevToolsProtocolEventReceived += (_, e) =>
            {
                try
                {
                    using var d = JsonDocument.Parse(e.ParameterObjectAsJson);
                    if (d.RootElement.GetProperty("name").GetString() == Binding)
                        st.OnMessage?.Invoke(d.RootElement.GetProperty("payload").GetString() ?? "");
                }
                catch (Exception ex) { Program.LogIgnored("IsoWorld.Binding", ex); }
            };
            // 文書が入れ替わったら、覚えている番号を捨てる（番号は使い回されることがある）
            core.GetDevToolsProtocolEventReceiver("Runtime.executionContextsCleared").DevToolsProtocolEventReceived += (_, _) => st.Context = null;
            core.GetDevToolsProtocolEventReceiver("Runtime.executionContextDestroyed").DevToolsProtocolEventReceived += (_, e) =>
            {
                try
                {
                    using var d = JsonDocument.Parse(e.ParameterObjectAsJson);
                    if (d.RootElement.GetProperty("executionContextId").GetInt32() == st.ContextId) st.Context = null;
                }
                catch (Exception ex) { Program.LogIgnored("IsoWorld.Destroyed", ex); }
            };
            await core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
            await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
            await core.CallDevToolsProtocolMethodAsync("Runtime.addBinding",
                JsonSerializer.Serialize(new { name = Binding, executionContextName = World }));
            await core.CallDevToolsProtocolMethodAsync("Page.addScriptToEvaluateOnNewDocument",
                JsonSerializer.Serialize(new { source = Preload, worldName = World }));
        }
        catch (Exception ex) { Program.LogIgnored("IsoWorld.Setup", ex); }
    }

    private static async Task<int> CreateAsync(CoreWebView2 core, State st)
    {
        using var tree = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}"));
        var frameId = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
        using var made = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
            JsonSerializer.Serialize(new { frameId, worldName = World })));
        return st.ContextId = made.RootElement.GetProperty("executionContextId").GetInt32();
    }

    /// <summary>隔離環境で実行する。戻り値は ExecuteScriptAsync と同じく JSON（値が無い・失敗は "null"）</summary>
    public static async Task<string> EvalAsync(CoreWebView2 core, string script)
    {
        if (!States.TryGetValue(core, out var st)) return "null";
        await st.Ready;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var context = st.Context;
            try
            {
                context ??= st.Context = CreateAsync(core, st);
                int id = await context;
                var json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                    JsonSerializer.Serialize(new { expression = script, contextId = id, returnByValue = true }));
                using var d = JsonDocument.Parse(json);
                return d.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) ? v.GetRawText() : "null";
            }
            catch (Exception ex)
            {
                if (st.Context == context) st.Context = null;   // 移動で無くなった実行環境は、作り直して一度だけやり直す
                if (attempt == 1) Program.LogIgnored("IsoWorld.Eval", ex);
            }
        }
        return "null";
    }
}
