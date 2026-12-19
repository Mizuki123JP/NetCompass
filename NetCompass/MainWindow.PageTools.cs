using System.Text.Json;
using System.Windows;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── ページ操作の補助機能 ─────────
    // ① タイトルだけをコピー ② ページの先頭へ／末尾へ移動 ③ ページ内のリンク一覧

    // ① タイトルだけをコピー（編集メニュー。「タイトルとURLをコピー」のタイトルだけ版）
    private void CopyTitleOnly_Click(object s, RoutedEventArgs e)
    {
        var title = OneLine(_current?.Title);
        if (title.Length == 0) { StatusText.Text = "コピーできるタイトルがありません"; return; }
        try { Clipboard.SetText(title); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.PageTools.CopyTitleOnly_Click", ex); StatusText.Text = "コピーできませんでした"; return; }
        StatusText.Text = "タイトルをコピーしました";
    }

    // ② ページの先頭へ／末尾へ移動（表示メニュー）。ページ全体がスクロールするときはそれを、
    //    アプリのように中の枠だけがスクロールするページ（PDF ビューアーなど）では、画面の真ん中にある枠を動かす
    private const string ScrollScript = """
    (() => {
      const bottom = %BOTTOM%;
      let el = document.scrollingElement || document.documentElement;
      if (el.scrollHeight - el.clientHeight < 2) {
        let e = document.elementFromPoint(innerWidth / 2, innerHeight / 2);
        while (e && e !== document.body && e !== document.documentElement) {
          const oy = getComputedStyle(e).overflowY;
          if ((oy === 'auto' || oy === 'scroll') && e.scrollHeight - e.clientHeight > 2) { el = e; break; }
          e = e.parentElement;
        }
      }
      el.scrollTo({ top: bottom ? el.scrollHeight : 0, behavior: 'instant' });
    })()
    """;

    private void ScrollToTop_Click(object s, RoutedEventArgs e) => ScrollPage(false);
    private void ScrollToBottom_Click(object s, RoutedEventArgs e) => ScrollPage(true);

    private void ScrollPage(bool bottom)
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) { StatusText.Text = "このタブは、いまは動かせません（休止中など）"; return; }
        AsyncHandler.Run(async () =>
        {
            await core.ExecuteScriptAsync(ScrollScript.Replace("%BOTTOM%", bottom ? "true" : "false"));
        }, "MainWindow.PageTools.ScrollPage");
    }

    // ③ ページ内のリンク一覧（表示メニュー）。開いた時点のページから集めるだけで、保存も送信もしない。
    //    ページの中の iframe の中や、Shadow DOM の中のリンクは集めない
    private const string LinkListScript = """
    (() => {
      const seen = new Set(), out = [];
      const clean = s => (s || '').replace(/\s+/g, ' ').trim();
      for (const a of document.querySelectorAll('a[href]')) {
        let href = '';
        try {
          href = typeof a.href === 'string' ? a.href : new URL(a.href.baseVal, document.baseURI).href;
        } catch { continue; }
        if (!href || href.length > 2000 || /^javascript:/i.test(href)) continue;
        let text = clean(a.innerText || a.textContent);
        if (!text) text = clean(a.getAttribute('aria-label') || a.getAttribute('title') || a.querySelector('img[alt]')?.getAttribute('alt'));
        if (text.length > 200) text = text.slice(0, 200) + '…';
        const key = href + '\n' + text;
        if (seen.has(key)) continue;
        seen.add(key);
        out.push([text, href]);
        if (out.length >= 5000) break;
      }
      return out;
    })()
    """;

    private void LinkList_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) { StatusText.Text = "このタブは、いまは動かせません（休止中など）"; return; }

        string json;
        try { json = await core.ExecuteScriptAsync(LinkListScript).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.PageTools.LinkList_Click.Script", ignoredEx1); StatusText.Text = "リンクを集められませんでした"; return; }

        var items = new List<LinkListWindow.LinkItem>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var row in doc.RootElement.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 2) continue;
                    var url = row[1].GetString();
                    if (string.IsNullOrEmpty(url)) continue;
                    items.Add(new LinkListWindow.LinkItem(row[0].GetString() ?? "", url));
                }
        }
        catch (JsonException ignoredEx2) { Program.LogIgnored("MainWindow.PageTools.LinkList_Click.Json", ignoredEx2); }

        if (items.Count == 0) { StatusText.Text = "このページには、リンクがありません"; return; }
        new LinkListWindow(this, items).Show();
    }, "MainWindow.PageTools.LinkList_Click");
}
