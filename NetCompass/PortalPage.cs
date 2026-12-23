using System.IO;
using System.Text.Json;

namespace NetCompass;

/// <summary>
/// NetCompass の自作ポータルサイト（netcompass://newtab）。
/// ホームページ・新しいタブに設定でき、検索・お気に入り・よく見るサイト・最近の履歴・便利リンクをまとめて表示する。
/// ページは毎回その場で組み立てる（開くたび・再読み込みのたびに最新の内容になる）。
/// </summary>
public static class PortalPage
{
    /// <summary>ポータルの行き先として使うアドレス（実際のサーバーは無い。開くとこのポータルが表示される）</summary>
    public const string Marker = "netcompass://newtab";

    /// <summary>netcompass://newtab（と、後ろに / や # が付いたもの）か</summary>
    public static bool IsPortal(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var s = url.Trim();
        if (!s.StartsWith("netcompass:", StringComparison.OrdinalIgnoreCase)) return false;
        s = s.Substring("netcompass:".Length).TrimStart('/');
        int end = s.IndexOfAny(new[] { '/', '?', '#' });
        if (end >= 0) s = s.Substring(0, end);
        return s.Equals("newtab", StringComparison.OrdinalIgnoreCase)
            || s.Equals("portal", StringComparison.OrdinalIgnoreCase)
            || s.Equals("home", StringComparison.OrdinalIgnoreCase);
    }

    private static string MimeOf(string file)
        => Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".ico" => "image/x-icon",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".svg" => "image/svg+xml",
            _ => "image/png",
        };

    /// <summary>画像ファイルを data URI にする（大きすぎるものは使わない）</summary>
    private static string? DataUri(string? path, ref int total)
    {
        try
        {
            if (path == null || !File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length > 30_000 || total + bytes.Length > 700_000) return null;
            total += bytes.Length;
            return $"data:{MimeOf(path)};base64," + Convert.ToBase64String(bytes);
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("PortalPage.DataUri", ignoredEx1); return null; }
    }

    private static bool IsSearchLike(string url)
        => url.Contains("/search", StringComparison.OrdinalIgnoreCase) || url.Contains("?q=", StringComparison.OrdinalIgnoreCase)
        || url.Contains("&q=", StringComparison.OrdinalIgnoreCase) || url.Contains("accounts.", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/login", StringComparison.OrdinalIgnoreCase) || url.Contains("/signin", StringComparison.OrdinalIgnoreCase);

    /// <param name="stealth">Stealth ウィンドウのとき true（履歴は載せない）</param>
    public static string Build(bool stealth) => ThemeManager.MetroPageCss(BuildRaw(stealth));

    private static string BuildRaw(bool stealth)
    {
        int total = 0;
        var favs = new List<object>();
        foreach (var f in App.Favorites.Items.Take(60))
        {
            // お気に入りに保存したアイコン → 無ければ、そのサイトで見たときに保存した favicon
            var icon = DataUri(FavoritesStore.IconPath(f.IconFile), ref total) ?? DataUri(SiteIcons.PathFor(f.Url), ref total);
            favs.Add(new { t = f.Title, u = f.Url, i = icon });
        }

        var freq = new List<object>();
        var recent = new List<object>();
        if (!stealth && App.Settings.Data.SaveHistory)
        {
            var items = App.History.Items.ToList();   // 新しい順

            // よく見るサイト：検索結果・ログイン画面を除いた閲覧のうち、ホストごとの回数が多い順（回数は表示しない）
            var top = items
                .Where(h => !IsSearchLike(h.Url) && HostOf(h.Url).Length > 0)
                .GroupBy(h => HostOf(h.Url))
                .OrderByDescending(g => g.Count())
                .Take(8);
            foreach (var g in top)
            {
                var root = RootOf(g.First().Url);
                freq.Add(new { t = g.Key.StartsWith("www.") ? g.Key.Substring(4) : g.Key, u = root,
                               i = DataUri(SiteIcons.PathFor(root), ref total) });
            }

            // 最近のページ（同じURLは1回だけ）
            foreach (var h in items.Where(h => !IsSearchLike(h.Url)).GroupBy(h => h.Url).Select(g => g.First()).Take(8))
                recent.Add(new { t = h.Title, u = h.Url, d = h.Time.ToString("M/d HH:mm"), i = DataUri(SiteIcons.PathFor(h.Url), ref total) });
        }

        // 続きから読む：アンカーを打ったページを、新しい順に（同じページは最後に打ったアンカーだけ）
        var cont = new List<object>();
        if (!stealth)
        {
            foreach (var a in AnchorStore.Items.OrderByDescending(x => x.CreatedAt)
                         .GroupBy(x => MainWindow.AnchorPageKey(x.Url)).Select(g => g.First()).Take(5))
            {
                var nm = a.Name.Length > 40 ? a.Name[..40] + "…" : a.Name;
                cont.Add(new { id = a.Id, t = a.Title.Length > 0 ? a.Title : a.Url, n = nm, d = a.CreatedAt.ToString("M/d HH:mm"), i = DataUri(SiteIcons.PathFor(a.Url), ref total) });
            }
        }

        var engines = SettingsStore.EngineTemplates.Select(kv => new { n = kv.Key, u = kv.Value }).ToList();
        var data = new
        {
            engine = App.Settings.Data.SearchEngine,
            template = App.Settings.SearchTemplate,
            engines,
            favs,
            cont,
            freq,
            recent,
            sets = stealth ? new List<object>() : TabSetStore.Sets.Take(20).Select(s => (object)new { n = s.Name, c = s.Items.Count }).ToList(),
            stealth,
            icon = ErrorPage.IconUri(),
        };
        // JsonSerializer は < > & を \u00XX にエスケープするので、</script> などでページが壊れない
        var json = JsonSerializer.Serialize(data);
        return Template.Replace("/*__MASCOT_CSS__*/", Mascot.Css).Replace("<!--__MASCOT__-->", Mascot.Html)
            .Replace("/*__ICON__*/", ErrorPage.IconUri()).Replace("/*__DATA__*/null", json);
    }

    private static string HostOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") ? u.Host : "";

    private static string RootOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) + "/" : url;

    private const string Template = """
<!DOCTYPE html>
<html lang="ja">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>NetCompass Start</title>
<link rel="icon" href="/*__ICON__*/">
<style>
  :root { --ink: #1F2D45; --sub: #6B7A94; --brand: #1F3F73; --edge: #7F8FA9; --line: #B7C3D8; --hover: #EAF2FD; }
  * { box-sizing: border-box; }
  html, body { margin: 0; min-height: 100%; }
  /* UI ゴシックではなく、Meiryo（メイリオ）で統一する。フォームの部品は既定でフォントを引き継がないので明示する */
  body { background: #F4F7FB; font-family: Meiryo, "メイリオ", "Hiragino Kaku Gothic ProN", sans-serif; font-size: 13px; line-height: 1.5; color: var(--ink); overflow-x: hidden; }
  button, input, select { font-family: inherit; }
  a { color: inherit; text-decoration: none; }

  /* ── 見出しの帯 ── */
  #top { background: linear-gradient(#C3D6F0, #B5CBEB); border-bottom: 1px solid var(--edge); }
  #top .in { max-width: 960px; margin: 0 auto; padding: 18px 24px; display: flex; align-items: center; gap: 14px; }
  #top .in > img, #top .in > svg { width: 48px; height: 48px; flex: none; }
  /* 字間は狭める（Meiryo の太字は横に広く見えるため） */
  #top h1 { margin: 0; font-size: 26px; font-weight: bold; letter-spacing: -0.015em; line-height: 1.2; color: var(--brand); }

  /* Noa は見出しの帯の下の線にとまる */
  #top .hato { margin: 0 0 -18px auto; align-self: flex-end; flex: none; }
  /*__MASCOT_CSS__*/

  /* ── 検索 ── */
  #bar { background: #E6EDF7; border-bottom: 1px solid var(--edge); }
  #bar .in { max-width: 960px; margin: 0 auto; padding: 22px 24px; }
  #sw { position: relative; }
  form { display: flex; align-items: stretch; height: 46px; border: 1px solid var(--edge); border-radius: 0; background: #fff; box-shadow: 0 1px 3px rgba(31, 63, 115, .15); overflow: hidden; }
  form:focus-within { border-color: #3B6AB0; box-shadow: 0 0 0 3px rgba(59, 106, 176, .22); }
  form select { border: 0; border-right: 1px solid #C5CEDD; background: #EEF2F8; padding: 0 10px; font-size: 12px; color: var(--ink); cursor: pointer; }
  form input { flex: 1; min-width: 0; border: 0; outline: 0; padding: 0 14px; font-size: 16px; color: var(--ink); }
  form button { border: 0; border-left: 1px solid var(--edge); padding: 0 28px; background: linear-gradient(#F3F7FD, #DCE5F3); font-size: 14px; font-weight: bold; color: var(--brand); cursor: pointer; }
  form button:hover { background: var(--hover); }
  #sug { display: none; position: absolute; z-index: 10; left: 0; right: 0; top: 100%; margin-top: 2px; background: #fff; border: 1px solid var(--edge); border-radius: 0; box-shadow: 0 4px 10px rgba(0, 0, 0, .18); overflow: hidden; }
  #sug div { padding: 7px 14px; font-size: 14px; cursor: pointer; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  #sug div.on, #sug div:hover { background: var(--hover); }

  /* ── 本体：カードを縦に並べる ── */
  #main { max-width: 960px; margin: 0 auto; padding: 24px 24px 12px; display: flex; flex-direction: column; gap: 20px; }
  .panel { min-width: 0; background: #fff; border: 1px solid var(--line); border-radius: 0; overflow: hidden; }
  .panel h2 { margin: 0; padding: 8px 14px; font-size: 13px; font-weight: bold; color: var(--brand); background: linear-gradient(#F7FAFE, #E9F0FA); border-bottom: 1px solid var(--line); }
  .panel ul { margin: 0; padding: 8px; list-style: none; display: grid; gap: 2px 8px; }
  .panel ul.tiles { grid-template-columns: repeat(auto-fill, minmax(min(210px, 100%), 1fr)); }
  .panel ul.rows { grid-template-columns: repeat(auto-fill, minmax(min(360px, 100%), 1fr)); }
  .panel ul.chips { display: flex; flex-wrap: wrap; gap: 8px; }
  .panel li { min-width: 0; }
  .panel li a { display: flex; align-items: center; gap: 9px; min-width: 0; padding: 7px 8px; border: 1px solid transparent; border-radius: 0; }
  .panel li a:hover, .panel li a:focus-visible { background: var(--hover); border-color: #BFD3EE; outline: 0; }
  .tiles li a { padding: 9px 10px; }
  .chips li a { padding: 5px 13px; border-color: var(--line); border-radius: 0; background: #F4F7FB; }
  .ic { flex: none; width: 16px; height: 16px; }
  .ic img { width: 16px; height: 16px; display: block; }
  .ic.blank { border: 1px solid #AEB9CD; border-radius: 0; background: #EEF2F8; }
  .t { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .m { flex: none; font-size: 11px; color: var(--sub); }
  .empty { padding: 16px 14px; color: var(--sub); font-size: 12px; }
  #foot { text-align: center; margin: 8px 0 34px; font-size: 11px; color: var(--sub); }
</style>
</head>
<body>
<div id="top"><div class="in">
  <img id="logo" alt="" style="display:none">
  <svg id="fallback" viewBox="0 0 64 64"><circle cx="32" cy="32" r="29" fill="#fff" stroke="#3B6AB0" stroke-width="4"/><path d="M32 8 L38 32 L32 56 L26 32Z" fill="#3B6AB0"/><path d="M32 8 L38 32 L26 32Z" fill="#E04A3A"/><circle cx="32" cy="32" r="3" fill="#fff"/></svg>
  <h1>NetCompass Start</h1>
  <!--__MASCOT__-->
</div></div>

<div id="bar"><div class="in"><div id="sw">
  <form id="form">
    <select id="engine" title="検索エンジン"></select>
    <input id="q" type="text" role="combobox" placeholder="検索ワード、またはアドレス" autocomplete="off" autofocus>
    <button type="submit">検索</button>
  </form>
  <div id="sug"></div>
</div></div></div>

<div id="main">
  <section class="panel" id="contpanel"><h2>続きから読む</h2><div id="cont"></div></section>
  <section class="panel"><h2>お気に入り</h2><div id="favs"></div></section>
  <section class="panel"><h2>よく見るサイト</h2><div id="freq"></div></section>
  <section class="panel" id="setpanel"><h2>タブセット</h2><div id="sets"></div></section>
  <section class="panel"><h2>最近のページ</h2><div id="recent"></div></section>
</div>
<div id="foot">&copy; 2026 NetCompass All Rights Reserved.</div>

<script>
(function () {
  var D = /*__DATA__*/null;
  var $ = function (id) { return document.getElementById(id); };
  function safe(u) { return /^(https?|file):/i.test(u || ''); }
  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }

  // タブセットのアイコン：タブが2つ付いたフォルダー。色は欄の見出しに合わせる
  var setColor = getComputedStyle(document.querySelector('#setpanel h2')).color;
  var TABS_ICON = 'data:image/svg+xml,' + encodeURIComponent("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16' fill='" + setColor + "'><path d='M1 2h5v3H1z'/><path d='M7 2h5v3H7z' opacity='.45'/><path d='M1 5h14v9H1z'/></svg>");
  if (D.icon) { $('logo').src = D.icon; $('logo').style.display = ''; $('fallback').style.display = 'none'; }

  var sel = $('engine'), found = false;
  (D.engines || []).forEach(function (e) {
    var o = el('option', null, e.n); o.value = e.u; sel.appendChild(o);
    if (e.u === D.template) { o.selected = true; found = true; }
  });
  if (!found && D.template) { var c = el('option', null, D.engine || 'カスタム'); c.value = D.template; c.selected = true; sel.appendChild(c); }
  function go(q) {
    q = (q || '').trim();
    if (!q) return;
    if (/^https?:\/\//i.test(q)) { location.href = q; return; }
    if (q.indexOf(' ') < 0 && q.indexOf('.') > 0) { location.href = 'https://' + q; return; }
    location.href = sel.value.replace('{q}', encodeURIComponent(q));
  }
  $('form').addEventListener('submit', function (ev) { ev.preventDefault(); go($('q').value); });

  // ── 検索候補（サジェスト）：取得は NetCompass 本体に頼む（このページから外のサイトへは直接つなげないため） ──
  var sug = $('sug'), reqId = 0, timer = null, items = [], cur = -1, typed = '';
  var hasHost = !!(window.chrome && window.chrome.webview);
  function closeSug() { sug.style.display = 'none'; sug.textContent = ''; items = []; cur = -1; }
  function showSug(list) {
    sug.textContent = ''; items = list; cur = -1;
    if (!list.length) { sug.style.display = 'none'; return; }
    list.forEach(function (text, i) {
      var d = el('div', null, text);
      d.addEventListener('mousedown', function (ev) { ev.preventDefault(); $('q').value = text; closeSug(); go(text); });
      sug.appendChild(d);
    });
    sug.style.display = 'block';
  }
  function mark(n) {
    var ds = sug.children;
    if (!ds.length) return;
    var k = ds.length + 1; cur = (((n + 1) % k) + k) % k - 1;   // -1 は「入力した文字そのまま」
    for (var i = 0; i < ds.length; i++) ds[i].className = i === cur ? 'on' : '';
    $('q').value = cur >= 0 ? items[cur] : typed;
  }
  if (hasHost) {
    window.chrome.webview.addEventListener('message', function (ev) {
      var m = ev.data;
      if (m && m.t === 'suggest' && m.id === reqId && $('q').value.trim() === m.q) showSug(m.list || []);
    });
    $('q').addEventListener('input', function () {
      typed = $('q').value; clearTimeout(timer);
      var q = typed.trim();
      if (!q) { reqId++; closeSug(); return; }
      timer = setTimeout(function () {
        var o = sel.options[sel.selectedIndex];
        window.chrome.webview.postMessage({ t: 'suggest', id: ++reqId, q: q, engine: o ? o.text : '' });
      }, 120);
    });
    $('q').addEventListener('keydown', function (ev) {
      if (ev.key === 'ArrowDown') { ev.preventDefault(); mark(cur + 1); }
      else if (ev.key === 'ArrowUp') { ev.preventDefault(); mark(cur - 1); }
      else if (ev.key === 'Escape') { if (cur >= 0) $('q').value = typed; closeSug(); }
    });
    $('q').addEventListener('blur', function () { setTimeout(closeSug, 100); });
    sel.addEventListener('change', function () { reqId++; closeSug(); });
  }

  // 1行。アイコンは保存済みの favicon があるときだけ表示（無ければ、中身のない小さな枠）
  function row(title, url, img, meta) {
    var li = el('li'), a = el('a'); if (safe(url)) a.href = url; a.title = url;
    var ic = el('span', img ? 'ic' : 'ic blank');
    if (img) { var im = new Image(); im.src = img; im.alt = ''; ic.appendChild(im); }
    a.appendChild(ic); a.appendChild(el('span', 't', title || url));
    if (meta) a.appendChild(el('span', 'm', meta));
    li.appendChild(a); return li;
  }
  function fill(id, items, emptyText, cls) {
    var box = $(id);
    if (!items.length) { box.appendChild(el('div', 'empty', emptyText)); return; }
    var ul = el('ul', cls); items.forEach(function (li) { ul.appendChild(li); }); box.appendChild(ul);
  }
  var none = D.stealth ? 'Stealth では表示しません' : '履歴がたまると、ここに並びます';
  fill('favs', (D.favs || []).slice(0, 12).map(function (f) { return row(f.t, f.u, f.i); }), 'お気に入りはまだありません（ページを開いて Ctrl+D）', 'tiles');
  fill('freq', (D.freq || []).map(function (f) { return row(f.t, f.u, f.i); }), none, 'tiles');
  fill('recent', (D.recent || []).map(function (h) { return row(h.t, h.u, h.i, h.d); }), none, 'rows');
  // 続きから読む：アンカーを打ったページ。押すと、そのページを開いて、アンカーの位置まで移動する
  if (!(D.cont || []).length) $('contpanel').style.display = 'none';
  else fill('cont', D.cont.map(function (c) {
    var li = el('li'), a = el('a'); a.href = '#'; a.title = 'このページを開いて、アンカーの位置まで移動する';
    var ic = el('span', c.i ? 'ic' : 'ic blank');
    if (c.i) { var im = new Image(); im.src = c.i; im.alt = ''; ic.appendChild(im); }
    a.appendChild(ic);
    a.appendChild(el('span', 't', c.n && c.n !== c.t ? c.t + '　▸ ' + c.n : c.t));
    a.appendChild(el('span', 'm', c.d));
    a.addEventListener('click', function (ev) { ev.preventDefault(); if (hasHost) window.chrome.webview.postMessage({ t: 'openanchor', id: c.id }); });
    li.appendChild(a); return li;
  }), '', 'rows');
  if (D.stealth) $('setpanel').style.display = 'none';
  else fill('sets', (D.sets || []).map(function (s) {
    var li = el('li'), a = el('a'); a.href = '#'; a.title = 'このタブセットを開く';
    var ic = el('span', 'ic'), im = el('img'); im.alt = ''; im.src = TABS_ICON; ic.appendChild(im);
    a.appendChild(ic); a.appendChild(el('span', 't', s.n)); a.appendChild(el('span', 'm', s.c + ' 個'));
    a.addEventListener('click', function (ev) { ev.preventDefault(); if (hasHost) window.chrome.webview.postMessage({ t: 'openset', name: s.n }); });
    li.appendChild(a); return li;
  }), '「ツール」→「タブセット」で、開いているタブを保存できます', 'chips');
  $('q').focus();
})();
</script>
</body>
</html>
""";
}
