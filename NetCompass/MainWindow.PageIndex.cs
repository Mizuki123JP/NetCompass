using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

// 履歴の「本文検索」用に、ページを読み終えたあと本文の先頭の一部を取り出して、索引（PageIndex）に入れる。
//   ・環境設定でオンのときだけ。履歴を保存しない設定・Stealth・自作ページ・エラーページ・休止中・休止したタブは対象外
//   ・パスワード入力欄のあるページ、HTML 以外（PDF・画像など）、サイトごとの設定で「本文を保存しない」にしたサイトは対象外
//   ・動的に描画されるページが落ち着くのを少し待ってから取り出す。待つ間に別のページへ移っていたら捨てる
public partial class MainWindow
{
    private static readonly string PageTextScript =
        "(function(){try{"
        + "var ct=document.contentType;if(ct&&ct!=='text/html'&&ct!=='application/xhtml+xml')return null;"
        + "if(document.querySelector('input[type=password]'))return null;"
        + "var r=document.querySelector('article,main,[role=main]');"
        + "var s=(r&&r.innerText&&r.innerText.length>400)?r.innerText:(document.body?document.body.innerText:'');"
        + "s=(s||'').replace(/\\s+/g,' ').trim();"
        + "return s.length>" + PageIndex.MaxChars + "?s.substring(0," + PageIndex.MaxChars + "):s;"
        + "}catch(e){return null;}})()";

    private void IndexPageText(BrowserTab tab, CoreWebView2 core)
    {
        var cfg = App.Settings.Data;
        if (!cfg.IndexPageText || !cfg.SaveHistory || IsStealth || tab.IsStealth || tab.ShowingPortal || tab.ErrorUrl != null) return;
        var url = core.PageUrl();
        var key = PageIndex.KeyOf(url);
        if (key.Length == 0) return;
        var origin = SiteStore.OriginOf(url);
        if (origin.Length == 0 || SiteStore.TextIndexExcluded(origin)) return;

        AsyncHandler.Run(async () =>
        {
            await Task.Delay(1500);
            if (tab.HostWindow != this || !_tabs.Contains(tab) || tab.IsSleeping || tab.WebView.CoreWebView2 != core) return;
            if (IsStealth || tab.IsStealth || tab.ShowingPortal || tab.ErrorUrl != null) return;
            if (PageIndex.KeyOf(core.PageUrl()) != key) return;   // 待つ間に別のページへ移った
            if (!App.Settings.Data.IndexPageText) return;      // 待つ間に、設定がオフになった
            var json = await core.ExecuteScriptAsync(PageTextScript);
            string? text;
            try { text = JsonSerializer.Deserialize<string?>(json); }
            catch (JsonException) { return; }
            if (text == null) return;
            PageIndex.Add(key, core.DocumentTitle, text);
        }, "MainWindow.IndexPageText");
    }
}
