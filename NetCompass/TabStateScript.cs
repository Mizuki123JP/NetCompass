using System.Text.Json;

namespace NetCompass;

/// <summary>
/// タブを休止する直前のページ状態（スクロール位置・スクロール可能な要素の位置・入力途中のフォーム）を取得し、
/// 休止から再開したときに元の状態へ近づけるためのスクリプト。
/// パスワードやクレジットカード番号・ワンタイムコードなどの機密項目は保存も復元もしない。
/// </summary>
public static class TabStateScript
{
    /// <summary>休止前にページの状態を取得するスクリプト（JSON 文字列を返す）</summary>
    public static string BuildCaptureScript(bool includeForms)
        => "(function(INCLUDE_FORMS){\n" + CaptureBody + "\n})(" + (includeForms ? "true" : "false") + ");";

    /// <summary>再開後にページの状態を復元するスクリプト</summary>
    public static string BuildRestoreScript(string stateJson, bool restoreForms)
        => "(function(STATE,RESTORE_FORMS){\n" + RestoreBody + "\n})(" + stateJson + "," + (restoreForms ? "true" : "false") + ");";

    /// <summary>
    /// 入力途中（まだ送信・保存していない）の内容がページにあるかを調べるスクリプト。true / false を返す。
    /// 自動休止の前に使い、あれば休止しない（休止は WebView2 を破棄するので、書きかけの文章が消えるため）。
    ///  ・textarea / 文字の input（パスワードも含む。保存はしないが、消えるのは同じ）: 初期値から変わっていて、空でないもの
    ///  ・チェックボックス・ラジオ: 初期値から変わっているもの
    ///  ・contenteditable（リッチエディタ・チャット欄など）: 文字が入っているもの
    ///  ・同じ生成元の iframe の中も調べる（別のサイトの iframe は、ブラウザーの制約で中を見られない）
    ///  ・検索欄（type=search、role=searchbox/combobox）は対象外
    /// </summary>
    public const string HasUnsavedInputScript = """
(function(){
  function dirtyIn(doc, depth){
    var nodes;
    try{ nodes = doc.querySelectorAll('input, textarea, [contenteditable]'); }catch(e){ return false; }
    for(var i = 0; i < nodes.length; i++){
      var el = nodes[i];
      if(el.disabled || el.readOnly) continue;
      var role = (el.getAttribute('role') || '').toLowerCase();
      if(role === 'searchbox' || role === 'combobox' || role === 'search') continue;
      var tag = el.tagName.toLowerCase();
      if(tag === 'textarea'){
        if(el.value !== el.defaultValue && el.value.trim() !== '') return true;
        continue;
      }
      if(tag === 'input'){
        var t = (el.getAttribute('type') || el.type || 'text').toLowerCase();
        if(t === 'checkbox' || t === 'radio'){ if(el.checked !== el.defaultChecked) return true; continue; }
        if(t === 'text' || t === 'email' || t === 'tel' || t === 'url' || t === 'number' || t === 'password'){
          if(el.value !== el.defaultValue && el.value.trim() !== '') return true;
        }
        continue;
      }
      var ce = el.getAttribute('contenteditable');
      if(ce !== null && ce.toLowerCase() !== 'false' && el.isContentEditable){
        if(el.parentElement && el.parentElement.isContentEditable) continue;   // 入れ子の編集領域は外側だけ見る
        if((el.textContent || '').trim() !== '') return true;
      }
    }
    var all = doc.querySelectorAll('*');
    for(var k = 0; k < all.length; k++){
      if(all[k].shadowRoot && dirtyIn(all[k].shadowRoot, depth)) return true;
    }
    if(depth < 3){
      var frames = doc.querySelectorAll('iframe, frame');
      for(var j = 0; j < frames.length; j++){
        var d = null;
        try{ d = frames[j].contentDocument; }catch(e){}
        if(d && dirtyIn(d, depth + 1)) return true;
      }
    }
    return false;
  }
  try{ return dirtyIn(document, 0); }catch(e){ return false; }
})();
""";

    /// <summary>ExecuteScriptAsync の戻り値（JSON エンコードされた文字列）から生の JSON を取り出す</summary>
    public static string? UnwrapResult(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw == "null") return null;
        try
        {
            var json = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(json)) return null;
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? json : null;
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("TabStateScript.UnwrapResult", ignoredEx1); return null; }
    }

    /// <summary>リダイレクト等で別ページ（ログイン画面など）に変わったときに復元しないよう、同じページか判定する</summary>
    public static bool IsSamePage(string? savedUrl, string? currentUrl)
    {
        if (string.IsNullOrWhiteSpace(savedUrl) || string.IsNullOrWhiteSpace(currentUrl)) return false;
        if (!Uri.TryCreate(savedUrl, UriKind.Absolute, out var a) || !Uri.TryCreate(currentUrl, UriKind.Absolute, out var b))
            return false;
        return string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)
            && a.Port == b.Port
            && string.Equals(a.AbsolutePath, b.AbsolutePath, StringComparison.Ordinal)
            && string.Equals(a.Query, b.Query, StringComparison.Ordinal);
    }

    private const string CommonHelpers = """
var SENSITIVE_AC = /\b(current-password|new-password|one-time-code|webauthn|cc-number|cc-csc|cc-exp|cc-exp-month|cc-exp-year|cc-name|cc-given-name|cc-additional-name|cc-family-name|cc-type)\b/i;
var SENSITIVE_KEY = /(password|passwd|pwd|passcode|secret|token|csrf|otp|totp|2fa|mfa|pin\b|cvv|cvc|csc|card[-_ ]?num|credit[-_ ]?card|security[-_ ]?code|パスワード|暗証番号|セキュリティコード|カード番号|認証コード|ワンタイム)/i;

function isSensitive(el){
  if(!el) return true;
  if(el.disabled || el.readOnly) return true;
  var tag = (el.tagName || '').toLowerCase();
  if(tag === 'input'){
    var type = (el.getAttribute('type') || el.type || 'text').toLowerCase();
    if(type === 'password' || type === 'hidden' || type === 'file' || type === 'submit' || type === 'button' || type === 'reset' || type === 'image') return true;
  }
  var ac = el.getAttribute('autocomplete') || '';
  if(ac && SENSITIVE_AC.test(ac)) return true;
  var key = (el.name || '') + ' ' + (el.id || '') + ' ' + (el.getAttribute('placeholder') || '') + ' ' + (el.getAttribute('aria-label') || '');
  if(key && SENSITIVE_KEY.test(key)) return true;
  return false;
}

function cssEsc(s){
  if(window.CSS && CSS.escape) return CSS.escape(s);
  return String(s).replace(/([^a-zA-Z0-9_-])/g, '\\$1');
}

function cssPath(el){
  if(!el || el.nodeType !== 1) return '';
  var parts = [];
  var cur = el;
  while(cur && cur.nodeType === 1 && cur !== document.documentElement){
    if(cur.id){
      var idSel = '#' + cssEsc(cur.id);
      try{
        if(document.querySelectorAll(idSel).length === 1){
          parts.unshift(idSel);
          break;
        }
      }catch(e){}
    }
    var tag = cur.tagName.toLowerCase();
    var idx = 1, sib = cur;
    while((sib = sib.previousElementSibling) !== null){
      if(sib.tagName === cur.tagName) idx++;
    }
    parts.unshift(tag + ':nth-of-type(' + idx + ')');
    cur = cur.parentElement;
    if(parts.length > 16) break;
  }
  return parts.join('>');
}
""";

    private const string CaptureBody = CommonHelpers + """

try{
  var sx = window.scrollX || document.documentElement.scrollLeft || (document.body ? document.body.scrollLeft : 0) || 0;
  var sy = window.scrollY || document.documentElement.scrollTop || (document.body ? document.body.scrollTop : 0) || 0;
  var state = { sx: Math.round(sx), sy: Math.round(sy), sc: [], f: [] };

  // ページ内のスクロール可能な領域（チャット・一覧・本文枠など）の位置も保存
  var all = document.querySelectorAll('*');
  for(var i = 0; i < all.length && state.sc.length < 20; i++){
    var el = all[i];
    if(el === document.documentElement || el === document.body) continue;
    if(el.scrollTop > 0 || el.scrollLeft > 0){
      var p = cssPath(el);
      if(p) state.sc.push({ p: p, sl: Math.round(el.scrollLeft), st: Math.round(el.scrollTop) });
    }
  }

  // フォーム入力の保存（設定がオンのときのみ、パスワード等を除外して保存）
  if(INCLUDE_FORMS){
    var nodes = document.querySelectorAll('input, textarea, select, [contenteditable="true"], [contenteditable=""]');
    var nameCounters = Object.create(null);
    for(var j = 0; j < nodes.length && state.f.length < 200; j++){
      var f = nodes[j];
      if(isSensitive(f)) continue;
      var tag = f.tagName.toLowerCase();
      var type = tag === 'input' ? (f.getAttribute('type') || f.type || 'text').toLowerCase() : (tag === 'textarea' || tag === 'select' ? tag : 'ce');
      if(type === 'ce' && !f.isContentEditable) continue;

      var nm = f.name || '';
      var nk = type + '|' + nm;
      var nidx = nameCounters[nk] || 0;
      nameCounters[nk] = nidx + 1;

      var path = cssPath(f);
      if(!path && !f.id && !nm) continue;

      if(tag === 'input' && (type === 'checkbox' || type === 'radio')){
        if(f.checked === f.defaultChecked) continue;
        state.f.push({ p: path, id: f.id || '', nm: nm, t: type, idx: nidx, c: !!f.checked, v: String(f.value || '').slice(0, 200) });
      } else if(tag === 'select'){
        var changed = false, sv = [];
        for(var o = 0; o < f.options.length; o++){
          var opt = f.options[o];
          if(opt.selected !== opt.defaultSelected) changed = true;
          if(opt.selected) sv.push(opt.value);
        }
        if(!changed) continue;
        state.f.push({ p: path, id: f.id || '', nm: nm, t: 'select', idx: nidx, si: f.selectedIndex, sv: sv.slice(0, 50) });
      } else if(type === 'ce'){
        var ceText = (f.innerText || '').slice(0, 20000);
        if(!ceText.trim()) continue;
        state.f.push({ p: path, id: f.id || '', nm: '', t: 'ce', idx: 0, ce: ceText });
      } else {
        var val = String(f.value || '');
        if(val === String(f.defaultValue || '')) continue;
        state.f.push({ p: path, id: f.id || '', nm: nm, t: type, idx: nidx, v: val.slice(0, 20000) });
      }
    }
  }

  if(state.sx === 0 && state.sy === 0 && state.sc.length === 0 && state.f.length === 0) return null;
  return JSON.stringify(state);
}catch(e){
  return null;
}
""";

    private const string RestoreBody = CommonHelpers + """

try{
  if(!STATE || typeof STATE !== 'object') return;
  var userInteracted = false;
  var stop = function(){ userInteracted = true; };
  window.addEventListener('wheel', stop, { once: true, passive: true });
  window.addEventListener('touchstart', stop, { once: true, passive: true });
  window.addEventListener('mousedown', stop, { once: true, passive: true });
  window.addEventListener('keydown', stop, { once: true, passive: true });

  function setNativeValue(el, val){
    var proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype
              : el.tagName === 'SELECT' ? HTMLSelectElement.prototype
              : HTMLInputElement.prototype;
    var desc = Object.getOwnPropertyDescriptor(proto, 'value');
    if(desc && desc.set) desc.set.call(el, val);
    else el.value = val;
  }

  function findField(item){
    var el = null;
    if(item.id){
      el = document.getElementById(item.id);
      if(el) return el;
    }
    if(item.p){
      try{ el = document.querySelector(item.p); }catch(e){}
      if(el) return el;
    }
    if(item.nm){
      var list = document.getElementsByName(item.nm);
      if(item.t === 'radio'){
        for(var i = 0; i < list.length; i++){
          if(list[i].type === 'radio' && list[i].value === item.v) return list[i];
        }
      }
      var matched = [];
      for(var j = 0; j < list.length; j++){
        var tag = list[j].tagName.toLowerCase();
        var tp = tag === 'input' ? (list[j].getAttribute('type') || list[j].type || 'text').toLowerCase() : tag;
        if(tp === item.t) matched.push(list[j]);
      }
      if(matched[item.idx]) return matched[item.idx];
      if(matched.length === 1) return matched[0];
    }
    return null;
  }

  function applyForms(){
    if(!RESTORE_FORMS || !Array.isArray(STATE.f) || STATE.f.length === 0) return;
    for(var i = 0; i < STATE.f.length; i++){
      var item = STATE.f[i];
      var el = findField(item);
      if(!el || isSensitive(el)) continue;
      try{
        if(item.t === 'checkbox' || item.t === 'radio'){
          if(el.checked !== !!item.c){
            el.checked = !!item.c;
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
          }
        } else if(item.t === 'select'){
          if(el.multiple && Array.isArray(item.sv)){
            var set = Object.create(null);
            for(var k = 0; k < item.sv.length; k++) set[item.sv[k]] = true;
            for(var o = 0; o < el.options.length; o++) el.options[o].selected = !!set[el.options[o].value];
          } else if(typeof item.si === 'number' && item.si >= 0 && item.si < el.options.length){
            el.selectedIndex = item.si;
          }
          el.dispatchEvent(new Event('input', { bubbles: true }));
          el.dispatchEvent(new Event('change', { bubbles: true }));
        } else if(item.t === 'ce'){
          if(el.isContentEditable && typeof item.ce === 'string'){
            el.innerText = item.ce;
            el.dispatchEvent(new Event('input', { bubbles: true }));
          }
        } else if(typeof item.v === 'string'){
          setNativeValue(el, item.v);
          el.dispatchEvent(new Event('input', { bubbles: true }));
          el.dispatchEvent(new Event('change', { bubbles: true }));
        }
      }catch(e){}
    }
  }

  function applyScroll(){
    if(userInteracted) return;
    if(STATE.sx || STATE.sy){
      try{ window.scrollTo(STATE.sx || 0, STATE.sy || 0); }catch(e){}
    }
    if(Array.isArray(STATE.sc)){
      for(var i = 0; i < STATE.sc.length; i++){
        var s = STATE.sc[i];
        try{
          var el = document.querySelector(s.p);
          if(el){ el.scrollLeft = s.sl || 0; el.scrollTop = s.st || 0; }
        }catch(e){}
      }
    }
  }

  applyForms();
  applyScroll();
  requestAnimationFrame(applyScroll);
  setTimeout(applyScroll, 180);
  setTimeout(function(){ if(!userInteracted) applyScroll(); }, 600);
}catch(e){}
""";
}
