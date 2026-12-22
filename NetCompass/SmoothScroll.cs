using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>Internet Explorer 11 風のなめらかスクロール（ホイールと PageUp / PageDown / Space）。</summary>
public static class SmoothScroll
{
    private const string Script = """
(() => {
  if (window.__ncSmooth) return; window.__ncSmooth = true;
  const DURATION = 280, anims = new Map();
  const ease = t => 1 - Math.pow(1 - t, 3);
  const root = () => document.scrollingElement || document.documentElement;
  const canScroll = (el, axis, dir) => {
    const pos = axis === 'y' ? el.scrollTop : el.scrollLeft;
    const max = axis === 'y' ? el.scrollHeight - el.clientHeight : el.scrollWidth - el.clientWidth;
    return max > 0 && (dir > 0 ? pos < max - 1 : pos > 0);
  };
  const find = (start, axis, dir) => {
    for (let el = start; el && el !== root() && el !== document.body; el = el.parentElement || el.getRootNode().host) {
      if (!(el instanceof Element)) continue;
      const cs = getComputedStyle(el);
      const ov = axis === 'y' ? cs.overflowY : cs.overflowX;
      if (!/auto|scroll|overlay/.test(ov)) continue;
      if (cs.scrollSnapType !== 'none') return null;
      if (canScroll(el, axis, dir)) return el;
      const ob = axis === 'y' ? cs.overscrollBehaviorY : cs.overscrollBehaviorX;
      if (ob !== 'auto' && el.scrollHeight > el.clientHeight) return null;
    }
    const r = root();
    for (const e of [r, document.body]) {
      if (!e) continue;
      const cs = getComputedStyle(e);
      if ((axis === 'y' ? cs.overflowY : cs.overflowX) === 'hidden' || cs.scrollSnapType !== 'none') return null;
    }
    return canScroll(r, axis, dir) ? r : null;
  };
  const animate = (el, axis, delta) => {
    const prop = axis === 'y' ? 'scrollTop' : 'scrollLeft';
    const max = axis === 'y' ? el.scrollHeight - el.clientHeight : el.scrollWidth - el.clientWidth;
    let a = anims.get(el);
    const same = a && a.axis === axis && Math.sign(a.to - el[prop]) === Math.sign(delta);
    const to = Math.max(0, Math.min(max, (same ? a.to : el[prop]) + delta));
    if (a) cancelAnimationFrame(a.id);
    a = { axis, to, from: el[prop], start: performance.now() };
    anims.set(el, a);
    const step = now => {
      const t = Math.max(0, Math.min(1, (now - a.start) / DURATION));
      el.scrollTo({ [axis === 'y' ? 'top' : 'left']: a.from + (a.to - a.from) * ease(t), behavior: 'instant' });
      if (t < 1) a.id = requestAnimationFrame(step); else anims.delete(el);
    };
    a.id = requestAnimationFrame(step);
  };
  const stop = () => { anims.forEach(a => cancelAnimationFrame(a.id)); anims.clear(); };
  addEventListener('mousedown', stop, true);
  const onWheel = e => {
    if (e.defaultPrevented || !e.cancelable || e.ctrlKey || e.metaKey) return;
    let dx = e.deltaX, dy = e.deltaY;
    if (e.shiftKey && !dx) { dx = dy; dy = 0; }
    const axis = Math.abs(dy) >= Math.abs(dx) ? 'y' : 'x';
    let d = axis === 'y' ? dy : dx;
    if (e.deltaMode === 1) d *= 40; else if (e.deltaMode === 2) d *= innerHeight;
    if (Math.abs(d) < 50) return;   // タッチパッドの細かい動きは、そのまま
    const el = find(e.composedPath()[0], axis, Math.sign(d));
    if (!el) return;
    e.preventDefault();
    animate(el, axis, d);
  };
  // 読み込み中の最初のホイールから効くように、先に登録しておく（後から付けると cancelable にならず、標準の動きになる）
  addEventListener('wheel', onWheel, { passive: false });
  // ページ側の window の処理（preventDefault）より後に動くよう、毎回いちばん後ろへ付け直す
  addEventListener('wheel', () => {
    removeEventListener('wheel', onWheel);
    addEventListener('wheel', onWheel, { passive: false });
  }, { capture: true, passive: true });
  const onKey = e => {
    if (e.defaultPrevented || e.ctrlKey || e.altKey || e.metaKey) return;
    const t = e.composedPath()[0];
    if (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT|BUTTON|VIDEO|AUDIO)$/.test(t.tagName)) return;
    const dir = e.key === 'PageDown' || (e.key === ' ' && !e.shiftKey) ? 1
              : e.key === 'PageUp' || (e.key === ' ' && e.shiftKey) ? -1 : 0;
    if (!dir) return;
    const el = find(t, 'y', dir);
    if (!el) return;
    e.preventDefault();
    animate(el, 'y', dir * Math.min(el.clientHeight, innerHeight) * 0.875);
  };
  // キーもホイールと同じく、ページ側の window の処理より後に動くようにする
  addEventListener('keydown', onKey);
  addEventListener('keydown', () => {
    removeEventListener('keydown', onKey);
    addEventListener('keydown', onKey);
  }, true);
})();
""";

    public static void Attach(CoreWebView2 core)
    {
        // 環境設定の「なめらかスクロールを使わない」がオンなら、何もしない
        if (App.Settings.Data.DisableSmoothScroll) return;
        try { _ = core.AddScriptToExecuteOnDocumentCreatedAsync(Script); }
        catch (Exception ex) { Program.LogIgnored("SmoothScroll.Attach", ex); }
    }
}
