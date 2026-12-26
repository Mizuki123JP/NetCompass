using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>アンカー1件（ページの中の、覚えておきたい位置）</summary>
public sealed class Anchor
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";   // 打った位置の文章（ページが伸び縮みしても見つけるため）
    public string Tag { get; set; } = "";
    public string Heading { get; set; } = "";   // 打った位置から一番近い見出し（h1〜h6）の文字。一覧やメニューの名前になる（v1.9.0〜。古いアンカーは空）
    public double Y { get; set; }                // 要素の一番上の位置
    public double Ratio { get; set; } = -1;      // 打った行の、要素の中での高さ（0〜1）。-1 は不明（v1.9.0より前のアンカー）
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string Quote { get; set; } = "";      // 打った位置の文字（40文字まで）。ウィンドウの幅などが変わっても、同じ文の位置に戻るため（v1.9.0〜。古いアンカーは空）
    public string Prefix { get; set; } = "";     // 打った位置の直前の文字（24文字まで）。同じ文が何度も出てくるページで、位置を絞るため
    public int Off { get; set; } = -1;           // 要素の本文の中での、打った文字の位置（目安）。-1 は不明
    public string CustomName { get; set; } = ""; // 自分で付けた名前。空なら、見出しや本文から自動で付ける
    public string Note { get; set; } = "";       // 一言メモ
    public bool Missing { get; set; }            // 最後に開いたとき・ページに目印を出したとき、位置が見つからなかった

    /// <summary>アンカーを見分ける印（ページ側とのやり取りに使う）</summary>
    [JsonIgnore] public string Id => CreatedAt.Ticks.ToString();
    /// <summary>一覧・メニューに出す名前。自分で付けた名前 → 一番近い見出し → 打った位置の文章 → ページのタイトル の順</summary>
    [JsonIgnore] public string Name => CustomName.Length > 0 ? CustomName : AutoName;
    /// <summary>名前を付けないときの、自動の名前</summary>
    [JsonIgnore] public string AutoName => Heading.Length > 0 ? Heading : Text.Length > 0 ? Text : Title;
    [JsonIgnore] public string Label => (Missing ? "⚠ " : "") + (Name == Title ? Name : Name + "  —  " + Title);
}

internal static class AnchorStore
{
    private static readonly string FilePath = Path.Combine(JsonFile.Dir, "anchors.json");
    private static List<Anchor>? _items;
    private static bool _canSave = true;

    public static List<Anchor> Items
    {
        get
        {
            if (_items != null) return _items;
            _items = new();
            try { if (File.Exists(FilePath)) _items = JsonSerializer.Deserialize<List<Anchor>>(JsonFile.ReadAllText(FilePath)) ?? new(); }
            catch (Exception ex) { _canSave = false; Program.LogIgnored("AnchorStore.Load", ex); }   // 読めないときは、上書きしない
            return _items;
        }
    }

    public static bool Save()
    {
        if (!_canSave) return false;
        try { JsonFile.WriteAtomic(FilePath, JsonSerializer.Serialize(Items)); return true; }
        catch (Exception ex) { Program.LogIgnored("AnchorStore.Save", ex); return false; }
    }
}

public partial class MainWindow
{
    /// <summary>
    /// 画面の上から fromTop・左から fromLeft（画面の大きさに対する割合）の位置の、段落・箇条書きの1項目・見出しなどを、アンカーにする。
    /// exact: 右クリックした位置そのものに打つ。false なら、固定ヘッダーの下から探す
    /// ctxAt: 右クリックを受けた時刻（Unix ミリ秒）。ページ側が控えた「右クリックした要素」がこの時刻のものなら、割合の位置ではなくその要素を使う（0 なら使わない）
    /// </summary>
    private void AddAnchor(BrowserTab tab, double fromTop, double fromLeft = 0.5, bool exact = false, long ctxAt = 0) => AsyncHandler.Run(async () =>
    {
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウでは、アンカーを保存しません"; return; }
        if (tab.ShowingPortal || tab.IsSleeping || tab.WebView.CoreWebView2 is not { } core
            || !ReadingListStore.IsSupported(core.PageUrl())) { StatusText.Text = "このページにはアンカーを打てません"; return; }
        var script = "(() => {" + SyncFind + AnchorScript.Helpers + AnchorScript.TextPos + """
            const root = el === document.scrollingElement;
            const top = root ? 0 : el.getBoundingClientRect().top;
            // 右クリックしたとき、ページ側が控えた「要素と、その中の位置」（画面の拡大率やスクロールのずれに左右されない）
            const c = window.__ncCtxAnchor;
            const dt = __CTXAT__ - (c ? c.t : 0);
            const ctx = __EXACT__ && __CTXAT__ > 0 && c && c.el && c.el.isConnected && dt > -500 && dt < 3000 ? c : null;
            let cx = innerWidth * __FX__;
            let py = Math.max(top + 4, innerHeight * __FROM__, __EXACT__ ? 0 : inset() + 6);
            if (ctx) { const r0 = ctx.el.getBoundingClientRect(); cx = r0.left + ctx.dx; py = r0.top + ctx.dy; }
            // 文字の乗っている「ひとかたまり」（段落・箇条書きの1項目・見出し・表のセル）を探す。
            // 画面に貼り付いた固定ヘッダーなどは飛ばし、ul・table などの入れ物は選ばない。見つからなければ、少しずつ下を探す
            let hit = null, qy = py, qx = cx;
            if (ctx) {
              // まず、右クリックした要素そのものから（行内の a・span なら、その段落・1項目・見出し）。右クリックした高さを含むものだけ選ぶ
              let e = blockOf(ctx.el);
              for (let n = 0; e && e !== document.body && e !== document.documentElement && n < 6; n++, e = e.parentElement) {
                const r = e.getBoundingClientRect();
                if (py < r.top - 4 || py > r.bottom + 4) continue;
                if (isBox(e, cx, py) && !fixedUp(e)) { hit = e; break; }
              }
            }
            for (let dy = 0; dy < 240 && !hit; dy += 12)
              for (const fx of [Math.min(0.95, Math.max(0.05, cx / innerWidth)), 0.5, 0.3, 0.15, 0.7]) {
                const x = innerWidth * fx, yy = py + dy;
                if (yy < 0 || yy >= innerHeight) continue;
                const first = document.elementsFromPoint(x, yy).find(e => !fixedUp(e));
                const e = first ? blockOf(first) : null;
                if (isBox(e, x, yy) && !fixedUp(e)) { hit = e; qy = yy; qx = x; break; }
              }
            const hr = hit ? hit.getBoundingClientRect() : null;
            const y = (hit ? hr.top - top : py - top) + el.scrollTop;
            const ratio = hit && hr.height > 0 ? Math.min(1, Math.max(0, (qy - hr.top) / hr.height)) : 0;
            // 打った位置の文字（と、その直前の文字）。ウィンドウの幅や文字の大きさが変わって折り返しが変わっても、同じ文の位置に戻るため
            let quote = '', prefix = '', off = -1;
            if (hit) {
              try {
                const f = ncFlat(hit);
                let cn = null, co = 0;
                if (ctx && ctx.cn && ctx.cn.isConnected) { cn = ctx.cn; co = ctx.co; }   // 右クリックしたとき、ページ側が控えた文字の位置
                else {
                  const cr = document.caretRangeFromPoint ? document.caretRangeFromPoint(qx, qy) : null;
                  if (cr) { cn = cr.startContainer; co = cr.startOffset; }
                  else if (document.caretPositionFromPoint) { const cp = document.caretPositionFromPoint(qx, qy); if (cp) { cn = cp.offsetNode; co = cp.offset; } }
                }
                let idx = -1;
                if (cn && cn.nodeType === 3) for (const x of f.nodes) if (x.n === cn) { idx = x.st + Math.min(co, cn.nodeValue.length); break; }
                if (idx >= 0) {
                  // 行の終わりより右を押したときは、次の行の頭を指すので、一つ手前（その行の最後の文字）にする
                  const inLine = k => { const q = ncRect(f, k); return !!q && qy >= q.top - 2 && qy <= q.bottom + 2; };
                  if (!inLine(idx) && idx > 0 && inLine(idx - 1)) idx--;
                  while (idx < f.s.length - 1 && /\s/.test(f.s[idx])) idx++;
                  quote = f.s.substr(idx, 40); prefix = f.s.substring(Math.max(0, idx - 24), idx); off = idx;
                  if (!quote.trim()) { quote = ''; prefix = ''; off = -1; }
                }
              } catch (x) { quote = ''; prefix = ''; off = -1; }
            }
            // 打った位置から一番近い（手前にある）見出し。<p> などの本文ではなく、見出しを名前にする
            let hd = null;
            for (const h of document.querySelectorAll('h1,h2,h3,h4,h5,h6,[role="heading"]')) {
              if (!h.getClientRects().length || !norm(h.textContent)) continue;
              const before = hit
                ? h === hit || !!(h.compareDocumentPosition(hit) & 4) || (hit.contains(h) && h.getBoundingClientRect().top - hr.top < 24)
                : h.getBoundingClientRect().top <= py;
              if (before) hd = h;
            }
            return { y, ratio, tag: hit ? hit.localName : '', text: hit ? norm(hit.textContent).slice(0, 60) : '', heading: hd ? norm(hd.textContent).slice(0, 80) : '', quote, prefix, off };
            })()
            """
            .Replace("__FROM__", fromTop.ToString("R", System.Globalization.CultureInfo.InvariantCulture))
            .Replace("__FX__", Math.Clamp(fromLeft, 0.05, 0.95).ToString("R", System.Globalization.CultureInfo.InvariantCulture))
            .Replace("__CTXAT__", ctxAt.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("__EXACT__", exact ? "true" : "false");
        try
        {
            using var json = JsonDocument.Parse(await core.ExecuteScriptAsync(script));
            var r = json.RootElement;
            if (r.ValueKind != JsonValueKind.Object) { StatusText.Text = "読み込みが終わってから、もう一度お試しください"; return; }
            AnchorStore.Items.Insert(0, new Anchor
            {
                Url = core.PageUrl(), Title = tab.Title, Y = r.GetProperty("y").GetDouble(),
                Tag = r.GetProperty("tag").GetString() ?? "", Text = r.GetProperty("text").GetString() ?? "",
                Heading = r.TryGetProperty("heading", out var hv) ? hv.GetString() ?? "" : "",
                Ratio = r.TryGetProperty("ratio", out var rv) ? rv.GetDouble() : -1,
                Quote = r.TryGetProperty("quote", out var qv) && qv.ValueKind == JsonValueKind.String ? qv.GetString() ?? "" : "",
                Prefix = r.TryGetProperty("prefix", out var pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString() ?? "" : "",
                Off = r.TryGetProperty("off", out var ov) && ov.ValueKind == JsonValueKind.Number ? ov.GetInt32() : -1,
            });
            var added = AnchorStore.Items[0].Name;
            if (added.Length > 30) added = added[..30] + "…";
            // 名前が見出しのとき、打った場所の本文も添える（どこに打たれたかが分かるように）
            var at = AnchorStore.Items[0].Text;
            if (at.Length > 16) at = at[..16] + "…";
            if (at.Length > 0 && AnchorStore.Items[0].Heading.Length > 0) added += "（" + at + "）";
            StatusText.Text = AnchorStore.Save() ? "アンカーを打ちました：" + added : "アンカーを保存できませんでした";
            ApplyAnchors(tab, core);   // 打った場所に目印を出す
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Anchor.Add", ex); StatusText.Text = "アンカーを打てませんでした"; }
    }, "MainWindow.Anchor.Add");

    private static async Task HookAnchorContextAsync(CoreWebView2 core)
    {
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(AnchorScript.ContextHook); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Anchor.HookContext", ex); }
    }

    /// <summary>
    /// アンカーの位置まで開く。打った文字（Quote）があれば、その文字の行まで。
    /// 元の要素が見つからない・要素の中に文字が無いときは、しばらく待ってから、ページ全体で近い文章を探し直す。
    /// それでも見つからなければ、打ったときの高さまで移動して、「切れている」印（Missing）を付ける
    /// </summary>
    private void OpenAnchor(Anchor a) => AsyncHandler.Run(async () =>
    {
        var curUrl = _current?.WebView.CoreWebView2?.PageUrl();
        if (curUrl == null || AnchorPageKey(curUrl) != AnchorPageKey(a.Url) || _current!.IsSleeping || _current.ShowingPortal)   // 「#」以降だけ違う同じページなら、開き直さない
        {
            var before = _tabs.ToHashSet();
            var adding = AddTabAsync(a.Url);
            var added = _tabs.FirstOrDefault(t => !before.Contains(t));   // タブは最初の await より前に一覧へ入る
            await adding;
            // 待っている間にタブを切り替えても、開いたタブを対象にする（閉じた・別のウィンドウへ移したときは何もしない）
            if (added != null && _tabs.Contains(added)) await ScrollAsync(added);
            return;
        }
        if (_current is { } current) await ScrollAsync(current);

        async Task ScrollAsync(BrowserTab tab)
        {
            tab.AnchorAutoKey = AnchorPageKey(a.Url);   // 開いたあとの自動スクロールと二重に動かないように
            await ScrollToAnchorAsync(tab, a, false);
        }
    }, "MainWindow.Anchor.Open");

    /// <summary>ページを開いたとき、そのページに最後に打ったアンカーの位置まで自動でスクロールする（設定がオンのときだけ）</summary>
    private void AutoScrollToAnchor(BrowserTab tab, CoreWebView2 core) => AsyncHandler.Run(async () =>
    {
        if (!App.Settings.Data.AnchorAutoScroll || IsStealth || tab != _current || tab.ShowingPortal || tab.IsSleeping) return;
        if (!ReadingListStore.IsSupported(core.PageUrl())) return;
        var key = AnchorPageKey(core.PageUrl());
        if (tab.AnchorAutoKey == key) return;   // 同じページの再読み込み・ページ内の移動では動かさない
        tab.AnchorAutoKey = key;
        var a = AnchorStore.Items.Where(x => AnchorPageKey(x.Url) == key).OrderByDescending(x => x.CreatedAt).FirstOrDefault();
        if (a == null) return;
        await ScrollToAnchorAsync(tab, a, true);
    }, "MainWindow.Anchor.AutoScroll");

    /// <summary>アンカーの位置まで、ページをスクロールする。auto: ページを開いたときの自動スクロール（利用者が自分でスクロールし始めたら、あきらめる。見つからなくても何も言わない）</summary>
    private async Task ScrollToAnchorAsync(BrowserTab tab, Anchor a, bool auto)
    {
        var script = "(() => {" + SyncFind + AnchorScript.Helpers + AnchorScript.TextPos + """
            const a = __DATA__;
            if (__AUTO__ && window.__ncUT) return 'user';   // 利用者が自分でスクロールなどを始めたので、自動では動かさない
            const root = el === document.scrollingElement;
            const top = root ? 0 : el.getBoundingClientRect().top;
            const pos = e => e.getBoundingClientRect().top - top + el.scrollTop;
            let hit = null;
            if (a.Text)
              for (const e of document.getElementsByTagName(a.Tag))
                if (norm(e.textContent).startsWith(a.Text) && (!hit || Math.abs(pos(e) - a.Y) < Math.abs(pos(hit) - a.Y))) hit = e;
            // 打った文字（Quote）を探す。元の要素の中に無ければ、遅れて読み込まれる内容を待ってから、ページ全体で探し直す
            const q = { quote: a.Quote, prefix: a.Prefix, off: a.Off };
            let f = null, idx = -1, how = 'ok';
            if (a.Quote) {
              if (hit) { f = ncFlat(hit); idx = ncFind(f, q); }
              if (idx < 0 && __LATE__ && document.body) {
                const fb = ncFlat(document.body), k = ncFind(fb, q);
                const L = k >= 0 ? ncAt(fb, k) : null;
                if (L) { hit = ncBlock(L.n); f = fb; idx = k; how = 'fuzzy'; }
              }
              if (idx < 0 && hit && !__LATE__) return false;   // もう少し待ってから、ページ全体で探す
            }
            if (a.Text && !hit && !__LAST__) return false;
            const ratio = Math.max(a.Ratio, 0);
            const lineRect = () => (hit && idx >= 0) ? ncRect(f, idx) : null;
            // 目的の行の、いまの画面での縦の位置
            const viewY = () => {
              const l = lineRect();
              if (l) return l.top;
              if (hit) { const r = hit.getBoundingClientRect(); return r.top + ratio * r.height; }
              return top + a.Y - el.scrollTop;
            };
            const y = viewY() - top + el.scrollTop;
            el.scrollTo({ top: Math.max(0, y - 12), behavior: 'instant' });
            // 固定ヘッダー（スクロールすると出てくるものも）に隠れないよう、出てきたあとで位置を合わせ直し、行を光らせる
            setTimeout(() => {
              const d = viewY() - (inset() + 12);
              if (Math.abs(d) > 2) el.scrollBy({ top: d, behavior: 'instant' });
              const l = lineRect();
              if (l) {
                const hr = hit.getBoundingClientRect(), b = document.createElement('div');
                b.style.cssText = 'position:fixed;z-index:2147483600;pointer-events:none;background:rgba(59,130,246,.3);left:' + hr.left + 'px;top:' + l.top + 'px;width:' + hr.width + 'px;height:' + l.height + 'px;';
                document.documentElement.appendChild(b);
                b.animate([{ opacity: 1 }, { opacity: 0 }], 1800).onfinish = () => b.remove();
              } else if (hit) hit.animate([{ outline: '3px solid #3b82f6' }, { outline: '3px solid transparent' }], 1800);
            }, 200);
            return (a.Text && !hit) ? 'y' : how;
            })()
            """;
        var data = JsonSerializer.Serialize(a);
        // 読み込みや、あとから足される内容を待ちながら、位置が見つかるまで試す（約12秒）
        int tries = auto ? 20 : 40;   // 自動のときは、約6秒であきらめる
        var anchorKey = AnchorPageKey(a.Url);
        string? settledKey = null;
        for (int i = 0; i < tries; i++)
        {
            await Task.Delay(300);
            if (_windowClosed || !_tabs.Contains(tab)) return;   // 待っている間にタブ・ウィンドウが閉じられた
            if (tab.IsSleeping || tab.WebView.CoreWebView2 is not { } core) continue;
            // 待っている間に、利用者が別のページへ移ったら、そのページを動かしたり「見つからない」印を付けたりしない
            // （自動のときは、そのページ自身のアンカーだけ。開くときは、転送先が落ち着く最初の約1秒のあとで別のページになったら）
            var curKey = AnchorPageKey(core.PageUrl());
            if (i == 3) settledKey = curKey;
            if (auto ? curKey != anchorKey : i > 3 && curKey != settledKey) return;
            if (auto)   // ページを開いてから利用者が触ったか（ホイール・キー・クリック・タッチ）を、ページ側で見張る
                await core.ExecuteScriptAsync("(()=>{if(window.__ncUT===undefined){window.__ncUT=false;const f=()=>{window.__ncUT=true;};for(const n of ['wheel','keydown','touchstart','mousedown'])addEventListener(n,f,{capture:true,passive:true,once:true});}})()");
            var result = await core.ExecuteScriptAsync(script
                .Replace("__LAST__", i >= 30 ? "true" : "false").Replace("__LATE__", i >= 6 ? "true" : "false")
                .Replace("__AUTO__", auto ? "true" : "false").Replace("__DATA__", data));
            if (result == "\"user\"") return;
            if (result == "\"ok\"")
            {
                SetAnchorMissing(a, false);
                if (auto) StatusText.Text = "前回打ったアンカーの位置へ移動しました：" + AnchorShortName(a);
                return;
            }
            if (result == "\"fuzzy\"")
            {
                SetAnchorMissing(a, false);
                StatusText.Text = auto ? "前回打ったアンカーの近くへ移動しました（ページの内容が変わっていました）：" + AnchorShortName(a)
                    : "ページの内容が変わっていたので、近い文章からアンカーの位置を見つけ直しました";
                return;
            }
            if (result == "\"y\"") break;
        }
        if (auto) return;
        SetAnchorMissing(a, true);
        StatusText.Text = "アンカーの文章が見つからなかったので、打ったときの高さまで移動しました（ページの内容が変わった可能性があります）";
    }

    /// <summary>ポータルの「続きから読む」から：いまのタブでそのページを開き、読み込みが終わったらアンカーの位置まで移動する（自動スクロールの設定には関わらない）</summary>
    private async Task OpenAnchorFromPortal(BrowserTab tab, CoreWebView2 core, string id)
    {
        if (IsStealth) return;
        var a = AnchorStore.Items.FirstOrDefault(x => x.Id == id);
        if (a == null || !tab.ShowingPortal || tab.WebView.CoreWebView2 != core) return;
        tab.AnchorAutoKey = AnchorPageKey(a.Url);   // 開いたあとの自動スクロールと二重に動かないように
        var done = new TaskCompletionSource();
        void OnDone(object? s, CoreWebView2NavigationCompletedEventArgs e) { core.NavigationCompleted -= OnDone; done.TrySetResult(); }
        core.NavigationCompleted += OnDone;
        core.Navigate(a.Url);
        await Task.WhenAny(done.Task, Task.Delay(15000));
        core.NavigationCompleted -= OnDone;
        if (tab.WebView.CoreWebView2 != core || tab.IsSleeping) return;
        await ScrollToAnchorAsync(tab, a, false);
    }

    private static string AnchorShortName(Anchor a) => a.Name.Length > 30 ? a.Name[..30] + "…" : a.Name;

    /// <summary>「位置が見つからない」印を付ける・外す（一覧に ⚠ が出る）</summary>
    private static void SetAnchorMissing(Anchor a, bool missing)
    {
        if (a.Missing == missing) return;
        a.Missing = missing;
        AnchorStore.Save();
    }

    /// <summary>ページ側から届いた、アンカーの位置が見つかった・見つからなかったの知らせ（そのページ自身のアンカーだけ受け付ける）</summary>
    private static void AnchorStateFromPage(string source, System.Text.Json.JsonElement root)
    {
        try
        {
            if (!root.TryGetProperty("id", out var idp) || idp.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("ok", out var okp) || okp.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return;
            var id = idp.GetString();
            var a = AnchorStore.Items.FirstOrDefault(x => x.Id == id && AnchorPageKey(x.Url) == AnchorPageKey(source));
            if (a != null) SetAnchorMissing(a, !okp.GetBoolean());
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Anchor.State", ex); }
    }

    /// <summary>画面の (fx, fy)（WebView の幅・高さに対する割合）に、すでに打ったアンカーがあれば返す（無ければ null）。Alt+K と、右クリックメニューの「このアンカーを削除」で共通</summary>
    private async Task<Anchor?> FindAnchorAtAsync(BrowserTab tab, double fx, double fy)
    {
        try
        {
            if (IsStealth || tab.ShowingPortal || tab.IsSleeping || tab.WebView.CoreWebView2 is not { } c2) return null;
            var js = "(()=>{const A=window.__ncAnchor;return A&&A.hitAt?A.hitAt(" + fx.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                + "," + fy.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "):'';})()";
            // ページが固まっていても、右クリックメニューが出なくならないように、待つのは少しだけ
            var task = c2.ExecuteScriptAsync(js);
            if (await Task.WhenAny(task, Task.Delay(800)) != task) return null;
            using var hj = JsonDocument.Parse(await task);
            if (tab.WebView.CoreWebView2 != c2) return null;   // 待っている間にページが入れ替わった
            var hid = hj.RootElement.ValueKind == JsonValueKind.String ? hj.RootElement.GetString() : null;
            if (string.IsNullOrEmpty(hid)) return null;
            // 丸が見えていれば削除できるようにする。ページ内の移動で丸が残った・保存分がもう無い場合も含む
            return AnchorStore.Items.FirstOrDefault(x => x.Id == hid) ?? (long.TryParse(hid, out var ticks) && ticks >= 0 && ticks <= DateTime.MaxValue.Ticks ? new Anchor { CreatedAt = new DateTime(ticks) } : null);
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Anchor.FindAt", ex); return null; }
    }

    /// <summary>アンカーを1件消して保存し、目印を更新する</summary>
    private void RemoveAnchorHit(Anchor hit)
    {
        var nm = hit.Name;
        if (nm.Length > 30) nm = nm[..30] + "…";
        if (!AnchorStore.Items.Remove(hit)) { RefreshAnchorMarks(); return; }   // メニューを開いている間に、一覧などで消えていた
        StatusText.Text = AnchorStore.Save() ? "アンカーを削除しました：" + nm : "アンカーを保存できませんでした";
        RefreshAnchorMarks();
    }

    /// <summary>Alt+K：マウスカーソルの位置にアンカーを打つ（すでにアンカーのある位置なら、消す）。カーソルがページの外なら、ページの中で最後にマウスがあった位置。それも無ければ、画面の上端</summary>
    private void AnchorAddAtCursor() => AsyncHandler.Run(async () =>
    {
        var tab = _current;
        if (tab == null) return;
        double fx = 0.5, fy = 0;
        bool exact = false;
        try
        {
            var p = System.Windows.Input.Mouse.GetPosition(tab.WebView);   // WebView の左上からの位置（DIP）
            double w = tab.WebView.ActualWidth, h = tab.WebView.ActualHeight;
            if (w > 0 && h > 0 && p.X >= 0 && p.Y >= 0 && p.X < w && p.Y < h)
            { fx = p.X / w; fy = p.Y / h; exact = true; }
            else if (tab.WebView.CoreWebView2 is { } core && !tab.ShowingPortal && !tab.IsSleeping)
            {
                // ページ側が控えた、最後のマウスの位置
                using var json = JsonDocument.Parse(await core.ExecuteScriptAsync(
                    "(()=>{const m=window.__ncMouse;return m?JSON.stringify(m):'';})()"));
                var str = json.RootElement.ValueKind == JsonValueKind.String ? json.RootElement.GetString() : null;
                if (!string.IsNullOrEmpty(str))
                {
                    using var m = JsonDocument.Parse(str);
                    if (m.RootElement.TryGetProperty("fx", out var x) && m.RootElement.TryGetProperty("fy", out var y)
                        && x.TryGetDouble(out var dx) && y.TryGetDouble(out var dy)
                        && dx >= 0 && dx <= 1 && dy >= 0 && dy <= 1)
                    { fx = dx; fy = dy; exact = true; }
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Anchor.AddAtCursor", ex); }
        // その位置に、すでにアンカーがあれば、打たずに消す（もう一度 Alt+K で解除）
        if (exact && await FindAnchorAtAsync(tab, fx, fy) is { } hit)
        {
            RemoveAnchorHit(hit);
            return;
        }
        AddAnchor(tab, fy, fx, exact);
    }, "MainWindow.Anchor.AddAtCursor");

    private void AnchorAdd_Click(object s, RoutedEventArgs e)
    {
        if (_current != null) AddAnchor(_current, 0);
    }

    private void AnchorList_Click(object s, RoutedEventArgs e)
    {
        // 閉じたら、一覧で削除したアンカーの目印を消す
        SubWindow.Open(new AnchorWindow(OpenAnchor) { Owner = this }, RefreshAnchorMarks);

    }

    internal static string AnchorPageKey(string url)
    {
        int i = url.IndexOf('#');
        return i < 0 ? url : url[..i];
    }

    /// <summary>このページに打ったアンカーの目印を、ページの上に出す（無ければ、出していた目印を消す）</summary>
    private void ApplyAnchors(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            if (tab.WebView.CoreWebView2 != core || IsStealth || tab.ShowingPortal || tab.IsSleeping) return;
            var key = AnchorPageKey(core.PageUrl());
            var list = AnchorStore.Items.Where(a => AnchorPageKey(a.Url) == key).ToList();
            // アンカーの無いページには、仕組みを入れない（入っていれば、目印を消すだけ）
            _ = core.ExecuteScriptAsync(list.Count == 0
                ? "window.__ncAnchor&&window.__ncAnchor.load([]);"
                : AnchorScript.Apply(list, SyncFind));
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Anchor.Apply", ex); }
    }

    /// <summary>開いているすべてのタブの、アンカーの目印を作り直す（削除したあとなど）</summary>
    private void RefreshAnchorMarks()
    {
        foreach (var t in _tabs.ToList())
            if (t.WebView.CoreWebView2 is { } core) ApplyAnchors(t, core);
    }

    /// <summary>メニューを開いたとき、新しいアンカーを最大10件並べる</summary>
    /// <summary>アンカー → ページを開いたとき、最後のアンカーへ移動（次に開くページから効く）</summary>
    private void AnchorAutoScroll_Click(object s, RoutedEventArgs e)
    {
        bool on = ((MenuItem)s).IsChecked;
        App.Settings.Data.AnchorAutoScroll = on;
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList()) w.AnchorAutoScrollMenu.IsChecked = on;
    }

    /// <summary>アンカー → スクロールバーのわきに目印を出す（開いているすべてのページに反映する）</summary>
    private void AnchorTicks_Click(object s, RoutedEventArgs e)
    {
        bool on = ((MenuItem)s).IsChecked;
        App.Settings.Data.AnchorTicks = on;
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList())
        {
            w.AnchorTicksMenu.IsChecked = on;
            w.RefreshAnchorMarks();
        }
    }

    private bool _anchorEditOpen;

    /// <summary>名前とメモの編集画面を出している間も、メニューバーの「アンカー」メニューを開いたままにする。
    /// 画面が出ている間は一覧の項目を押しても何も起きない（閉じる動作はいつも通り）。</summary>
    private bool ShowAnchorEditKeepingMenu(Anchor a)
    {
        var dlg = new AnchorEditWindow(a) { Owner = this };
        _anchorEditOpen = true;
        void Reopen()
        {
            if (!_anchorEditOpen || AnchorMenu.IsSubmenuOpen) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_anchorEditOpen && !AnchorMenu.IsSubmenuOpen) AnchorMenu.IsSubmenuOpen = true;
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        dlg.Loaded += (_, _) => Reopen();
        dlg.Activated += (_, _) => Reopen();
        try { return dlg.ShowDialog() == true; }
        finally
        {
            _anchorEditOpen = false;
            AnchorMenu.IsSubmenuOpen = false;   // 画面を閉じたら、メニューも閉じる
        }
    }

    private void AnchorMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, AnchorMenu)) return;
        for (int i = AnchorMenu.Items.Count - 1; i >= 0; i--)
            if (AnchorMenu.Items[i] is FrameworkElement fe && (fe.Tag as string) == "dyn") AnchorMenu.Items.RemoveAt(i);
        if (AnchorStore.Items.Count == 0)
            AnchorMenu.Items.Add(new MenuItem { Header = "（アンカーはありません）", IsEnabled = false, Tag = "dyn" });
        foreach (var a in AnchorStore.Items.Take(10))
        {
            var mi = new MenuItem { Header = (a.Missing ? "⚠ " : "") + a.Name.Replace("_", "__"), Tag = "dyn", ToolTip = (a.Note.Length > 0 ? a.Note + "\n" : "") + a.Title + "\n" + UrlHelper.ToDisplay(a.Url) };
            if (SiteIcons.Get(a.Url) is { } icon) mi.Icon = new Image { Source = icon, Width = 14, Height = 14 };
            mi.Click += (_, _) => { if (!_anchorEditOpen) OpenAnchor(a); };
            mi.PreviewMouseRightButtonUp += (_, ev) =>
            {
                ev.Handled = true;
                var cm = new ContextMenu { PlacementTarget = mi, Placement = PlacementMode.MousePoint, Style = (Style)FindResource("NcContextMenu") };
                var edit = new MenuItem { Header = "名前とメモを編集(_E)..." };
                edit.Click += (_, _) =>
                {
                    if (ShowAnchorEditKeepingMenu(a))
                    {
                        AnchorStore.Save();
                        mi.Header = (a.Missing ? "⚠ " : "") + a.Name.Replace("_", "__");
                        mi.ToolTip = (a.Note.Length > 0 ? a.Note + "\n" : "") + a.Title + "\n" + UrlHelper.ToDisplay(a.Url);
                    }
                };
                var del = new MenuItem { Header = "アンカーを削除(_D)" };
                del.Click += (_, _) => { AnchorStore.Items.Remove(a); AnchorStore.Save(); AnchorMenu.Items.Remove(mi); RefreshAnchorMarks(); };
                cm.Items.Add(edit);
                cm.Items.Add(del);
                cm.IsOpen = true;
            };
            AnchorMenu.Items.Add(mi);
        }
    }
}
