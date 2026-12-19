using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// 「フォントを強制する」機能。サイト側が指定した font-family を無効にして、環境設定で選んだフォントで本文などを表示する。
/// ・ページの読み込み前に、スタイルシートを差し込むスクリプトを登録する（すべてのフレームに効く）
/// ・設定を変えたときは、開いているページにもすぐ反映する
/// ・アイコン用のフォント（Font Awesome・Material Icons など）・SVG・数式・NetCompass 自身の表示は除く。
///   「コード・固定幅は除く」をオンにすると、code・pre・kbd・samp・tt も除く
/// 差し込みは CSSOM（adoptedStyleSheets）で行うので、サイトの CSP（style-src）に止められにくい
/// </summary>
internal static class ForceFont
{
    private sealed class State
    {
        public string Key = "";
        public bool Had;   // これまでに、強制のスタイルをこのタブへ入れたことがある（外すときだけ、開いているページに実行すればよい）
        public string? ScriptId;
        public int Version;
    }

    private static readonly ConditionalWeakTable<CoreWebView2, State> States = new();

    // クラス名が「まるごと一致」するときに除く（アイコンフォントを使う要素の目印）
    private static readonly string[] IconTokens =
    {
        "fa", "fas", "far", "fab", "fal", "fad", "fat", "icon", "icons", "iconfont", "glyphicon", "mdi", "bi", "ri", "codicon", "dashicons",
        "material-icons", "material-icons-outlined", "material-icons-round", "material-icons-sharp", "material-icons-two-tone",
        "material-symbols-outlined", "material-symbols-rounded", "material-symbols-sharp",
    };

    // クラス名が、この文字で始まるときに除く
    private static readonly string[] IconPrefixes =
    {
        "fa-", "glyphicon-", "icon-", "ico-", "mdi-", "bi-", "ri-", "ion-", "ionicon", "bx-", "bxs-", "bxl-", "typcn-", "uil-", "uit-",
        "octicon", "dashicons-", "material-icons", "material-symbols", "icofont", "feather-", "lucide-", "codicon-", "flaticon-",
    };

    /// <summary>強制するフォントを指定する CSS を作る（フォント名が空なら空文字）</summary>
    internal static string BuildCss(string fontName, bool keepCode)
    {
        var name = FontPrefs.Clean(fontName);
        if (name.Length == 0) return "";
        var family = "\"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\", sans-serif";

        var ex = new List<string>
        {
            "svg", "svg *", "math", "math *", "nc-reader", "i[class]",
            "[id^=\"__nc\"]", "[id^=\"__nc\"] *",
        };
        foreach (var t in IconTokens) ex.Add("[class~=\"" + t + "\"]");
        foreach (var p in IconPrefixes) { ex.Add("[class^=\"" + p + "\"]"); ex.Add("[class*=\" " + p + "\"]"); }
        if (keepCode) ex.AddRange(new[] { "code", "code *", "pre", "pre *", "kbd", "kbd *", "samp", "samp *", "tt", "tt *" });

        var sb = new StringBuilder();
        // html:root を頭に付けて、サイト側のルールより優先されやすくする
        sb.Append("html:root{font-family:").Append(family).Append(" !important}");
        sb.Append("html:root :not(").Append(string.Join(",", ex)).Append("){font-family:").Append(family).Append(" !important}");
        return sb.ToString();
    }

    /// <summary>スタイルシートを差し込む（css が空なら、差し込んだものを外す）。ページの読み込み前にも、開いているページにも使う</summary>
    private static string Script(string css) =>
        "(function(css){var F=window.__ncFF;"
        + "function off(){if(F){try{if(F.sh)document.adoptedStyleSheets=Array.prototype.filter.call(document.adoptedStyleSheets,function(x){return x!==F.sh;});}catch(e){}"
        + "try{if(F.st&&F.st.parentNode)F.st.parentNode.removeChild(F.st);}catch(e){}}window.__ncFF=null;}"
        + "if(!css){off();return;}"
        + "if(!F)F=window.__ncFF={};"
        + "function viaSheet(){try{if(!F.sh)F.sh=new CSSStyleSheet();F.sh.replaceSync(css);var a=Array.prototype.slice.call(document.adoptedStyleSheets);"
        + "if(a.indexOf(F.sh)<0){a.push(F.sh);document.adoptedStyleSheets=a;}return true;}catch(e){return false;}}"
        + "function viaStyle(){var e=document.documentElement;if(!e)return false;if(!F.st){F.st=document.createElement('style');F.st.id='__ncForceFont';}"
        + "F.st.textContent=css;if(F.st.parentNode!==e)e.appendChild(F.st);return true;}"
        + "if(viaSheet())return;"
        + "if(!viaStyle()){var o=new MutationObserver(function(){if(viaStyle())o.disconnect();});o.observe(document,{childList:true});}"
        + "})(" + JsonSerializer.Serialize(css) + ");";

    /// <summary>設定どおりに、このタブ（WebView2）へ反映する。何度呼んでもよい（設定が変わっていなければ、何もしない）</summary>
    public static void Apply(CoreWebView2 core)
    {
        try
        {
            var d = App.Settings.Data;
            var css = d.ForceFontEnabled ? BuildCss(d.ForceFontName, d.ForceFontKeepCode) : "";
            var st = States.GetValue(core, _ => new State());
            if (st.Key == css && st.Version > 0) return;
            st.Key = css;
            int ver = ++st.Version;
            bool hadBefore = st.Had;
            if (css.Length > 0) st.Had = true;
            _ = SyncAsync(core, st, ver, css, hadBefore);
        }
        catch (Exception ex) { Program.LogIgnored("ForceFont.Apply", ex); }
    }

    private static async Task SyncAsync(CoreWebView2 core, State st, int ver, string css, bool hadBefore)
    {
        try
        {
            var old = st.ScriptId;
            st.ScriptId = null;
            if (old != null) core.RemoveScriptToExecuteOnDocumentCreated(old);
            if (css.Length > 0)
            {
                var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(Script(css));
                // 待っている間に設定が変わっていたら、いま付けたものはすぐ外す（新しい方が付け直す）
                if (ver != st.Version) { core.RemoveScriptToExecuteOnDocumentCreated(id); return; }
                st.ScriptId = id;
            }
            if (ver == st.Version && (css.Length > 0 || hadBefore)) await core.ExecuteScriptAsync(Script(css));   // 開いているページにも、すぐ反映する
        }
        catch (Exception ex) { Program.LogIgnored("ForceFont.Sync", ex); }
    }
}
