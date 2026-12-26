namespace NetCompass;

/// <summary>
/// 「ウォッチ」用のスクリプト。
///  ・Pick: 「選択して要素を非表示」と同じ作りの要素選択UIで、監視したい場所を1か所選ぶ
///  ・Extract: セレクターで指定した要素の文字を取り出す（確認のたびに実行する）
///  ・Focus / Unfocus: MiniView を「ウォッチ専用の小窓」にするため、監視する要素だけを見せる／元に戻す
/// </summary>
public static class WatchScript
{
    /// <summary>
    /// 画面に実際に表示されている文字だけを取り出す関数 ncVis(e)（Pick・Extract・Focus で同じ結果にするため、1か所にまとめている）。
    /// display:none・visibility:hidden・透明・大きさがほぼ 0・画面の外に追い出された文字（読み上げ用の隠しテキストや、閉じているダイアログなど）は含めない。
    /// 取り出せなかったときは、従来の innerText / textContent にする
    /// </summary>
    private const string VisFn = """
function ncVis(e){var cache=new Map(),sx=window.scrollX||0,sy=window.scrollY||0,de=document.documentElement,W=Math.max(de.scrollWidth,innerWidth),H=Math.max(de.scrollHeight,innerHeight);
function vis(el){if(cache.has(el))return cache.get(el);var r=false;try{var cs=getComputedStyle(el);
r=cs.display!=='none'&&cs.visibility!=='hidden'&&cs.visibility!=='collapse'&&parseFloat(cs.opacity)>0.05;
if(r&&el!==e&&(cs.overflowX!=='visible'||cs.overflowY!=='visible')&&(el.offsetWidth<2||el.offsetHeight<2)&&cs.display!=='inline'&&cs.display!=='contents')r=false;
if(r&&el!==e&&el.parentElement)r=vis(el.parentElement);}catch(x){r=false;}cache.set(el,r);return r;}
var out=[],rg=document.createRange(),n;
var tw=document.createTreeWalker(e,NodeFilter.SHOW_TEXT,{acceptNode:function(n){var p=n.parentElement;if(!p)return NodeFilter.FILTER_REJECT;var g=p.tagName;if(g==='SCRIPT'||g==='STYLE'||g==='NOSCRIPT'||g==='TEMPLATE')return NodeFilter.FILTER_REJECT;return /\S/.test(n.nodeValue)?NodeFilter.FILTER_ACCEPT:NodeFilter.FILTER_REJECT;}});
while((n=tw.nextNode())){if(!vis(n.parentElement))continue;var ok=false;
try{rg.selectNodeContents(n);var rs=rg.getClientRects();for(var i=0;i<rs.length;i++){var r=rs[i];if(r.width>=2&&r.height>=2&&r.right+sx>0&&r.bottom+sy>0&&r.left+sx<W&&r.top+sy<H){ok=true;break;}}}catch(x){}
if(ok)out.push(n.nodeValue);}
var t=out.join(' ').replace(/\s+/g,' ').trim();
if(!t)t=((e.innerText||e.textContent||'')+'').replace(/\s+/g,' ').trim();
return t;}
""";

    private static string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    /// <summary>要素の選択を始める。もう一度実行すると終了する。選ぶと { t:'watchPick', sel, text, title } を C# に送る</summary>
    public static string Pick() => PickJs;

    /// <summary>
    /// 取り出した要素 e の文字を整えて返す部分（Extract と Focus で同じ結果にするため、1か所にまとめている。背景の確認と MiniView で値がずれて、変化と誤認しないため）。
    /// 要素の場合は、従来どおり先頭 MaxTextLength 文字まで。
    /// ページ全体の場合は、MaxPageTextLength 文字まで。それより長いと後ろの変化を見逃すので、先頭＋「全体の文字数とハッシュ」を付けて MaxPageTextLength 以内に収める
    /// </summary>
    private static string TextPart(string selector)
    {
        var norm = "var t=ncVis(e);";
        if (!WatchStore.IsPageSelector(selector))
            return norm + "return {ok:true,text:t.slice(0," + WatchStore.MaxTextLength + ")};";
        return norm
            + "if(t.length>" + WatchStore.MaxPageTextLength + "){var h=2166136261,n=t.length;"
            + "for(var i=0;i<n;i++){h^=t.charCodeAt(i);h=Math.imul(h,16777619)>>>0;}"
            + "t=t.slice(0," + (WatchStore.MaxPageTextLength - 40) + ")+'…[全'+n+'文字 #'+h.toString(16)+']';}"
            + "return {ok:true,text:t};";
    }

    /// <summary>要素の文字を取り出す。結果は { ok:true, text:"..." } か { ok:false }（ExecuteScriptAsync の戻り値は JSON 文字列）</summary>
    public static string Extract(string selector) =>
        "(function(s){" + VisFn + "try{var e=document.querySelector(s);if(!e)return {ok:false};"
        + TextPart(selector)
        + "}catch(x){return {ok:false};}})(" + Q(selector) + ");";

    /// <summary>監視する要素だけを見せて、ほかを隠す（ウォッチ専用の MiniView 用）。結果は Extract と同じ { ok, text }（見つからなければ ok:false）</summary>
    public static string Focus(string selector) =>
        "(function(s){" + VisFn + "var d=document,r=d.documentElement;if(!r)return {ok:false};"
        + "var e=null;try{e=d.querySelector(s);}catch(x){}"
        + "if(!e)return {ok:false};"
        + "if(!e.hasAttribute('data-nc-w')){"
        + "Array.prototype.forEach.call(d.querySelectorAll('[data-nc-w]'),function(n){n.removeAttribute('data-nc-w');});"
        + "e.setAttribute('data-nc-w','1');"
        + "var st=d.getElementById('__ncWatchCss');"
        + "if(!st){st=d.createElement('style');st.id='__ncWatchCss';r.appendChild(st);}"
        + "st.textContent='html,body{overflow:hidden!important;}body *{visibility:hidden!important;}[data-nc-w],[data-nc-w] *{visibility:visible!important;}';"
        + "try{e.scrollIntoView({block:'start',inline:'start'});}catch(x){}"
        + "var b=e.getBoundingClientRect();window.scrollTo(window.scrollX+b.left-4,window.scrollY+b.top-4);"
        + "}"
        + TextPart(selector)
        + "})(" + Q(selector) + ");";

    /// <summary>
    /// 本物のページではなく、「ブラウザーの確認中」「アクセス拒否」などの中間ページか（結果は true / false）。
    /// こうしたページは HTTP 200 で返ることがあり、その文字を値にすると、あとで本物のページが来たときに誤って「変化」になるため
    /// </summary>
    public const string IsInterstitial =
        "(function(){try{var t=(document.title||'').toLowerCase();"
        + "if(/just a moment|attention required|checking your browser|verify you are human|are you a robot|access denied|ロボットではありません/.test(t))return true;"
        + "if(document.getElementById('challenge-form')||document.getElementById('cf-challenge-running')"
        + "||document.querySelector('#challenge-running,.cf-browser-verification,iframe[src*=\"challenges.cloudflare.com\"]'))return true;"
        + "return false;}catch(x){return false;}})();";

    /// <summary>Focus で付けた表示を元に戻す</summary>
    public const string Unfocus =
        "(function(){var d=document;var st=d.getElementById('__ncWatchCss');if(st)st.remove();"
        + "Array.prototype.forEach.call(d.querySelectorAll('[data-nc-w]'),function(n){n.removeAttribute('data-nc-w');});})();";

    private static readonly string PickJs = ("""
(function(){
@@VISJS@@
var W=window.__ncWatchPick;
if(W){W.stop();return;}
W=window.__ncWatchPick={};
function post(o){try{o.src=location.href;window.__ncPost(JSON.stringify(o));}catch(e){}}
var box=document.createElement('div');
box.style.cssText='position:fixed;z-index:2147483646;pointer-events:none;background:rgba(60,140,255,.22);outline:2px solid #1560D0;display:none;';
var bar=document.createElement('div');
bar.style.cssText='position:fixed;z-index:2147483647;left:50%;top:8px;transform:translateX(-50%);background:#ECE9D8;color:#000;border:2px outset #fff;padding:4px 12px;font:12px sans-serif;pointer-events:none;';
var msg='ウォッチする場所を選択： クリック（Enter）で決定 / ↑↓ で範囲を広げる・狭める / Esc で終了';
bar.textContent=msg;
var root=document.documentElement;
root.appendChild(box);root.appendChild(bar);
var cur=null,trail=[];
function ok(el){return el&&el!==box&&el!==bar&&el!==document.body&&el!==root;}
function pick(e){var el=document.elementFromPoint(e.clientX,e.clientY);return ok(el)?el:null;}
function uniq(q){try{return document.querySelectorAll(q).length===1;}catch(e){return false;}}
function sel(el){
var o=el,p=[];
var attrs=['data-testid','data-test','data-qa','data-id','itemprop'];
while(el&&el.nodeType===1&&el!==root){
if(el.id){var q='#'+CSS.escape(el.id);if(uniq(q)){p.unshift(q);break;}}
var hit='';
for(var k=0;k<attrs.length;k++){var v=el.getAttribute(attrs[k]);if(v){var q2=el.tagName.toLowerCase()+'['+attrs[k]+'="'+String(v).replace(/["\\]/g,'')+'"]';if(String(v).indexOf('"')<0&&String(v).indexOf('\\')<0&&uniq(q2)){hit=q2;break;}}}
if(hit){p.unshift(hit);break;}
var i=1;
for(var c=el.previousElementSibling;c;c=c.previousElementSibling)if(c.tagName===el.tagName)i++;
p.unshift(el.tagName.toLowerCase()+':nth-of-type('+i+')');
el=el.parentElement;
}
var s=p.join('>');
try{return document.querySelector(s)===o?s:'';}catch(e){return '';}
}
function show(){
if(!cur){box.style.display='none';return;}
var r=cur.getBoundingClientRect(),b=box.style;
b.display='block';b.left=r.left+'px';b.top=r.top+'px';b.width=r.width+'px';b.height=r.height+'px';
}
function move(e){if(!e.isTrusted)return;var el=pick(e);if(el!==cur){cur=el;trail=[];}show();}
function block(e){e.preventDefault();e.stopPropagation();e.stopImmediatePropagation();}
function text(el){return ncVis(el).slice(0,2000);}
function decide(el){
var s=sel(el);
if(!s){bar.textContent='この場所は選べません。別の場所を選んでください';return;}
var t=text(el);
W.stop(true);
post({t:'watchPick',sel:s,text:t,title:document.title||''});
}
function click(e){if(!e.isTrusted){block(e);return;}block(e);var el=cur||pick(e);if(el)decide(el);}
function key(e){
if(!e.isTrusted)return;
if(e.key==='Escape'){e.preventDefault();W.stop();}
else if(e.key==='Enter'&&cur){block(e);decide(cur);}
else if(e.key==='ArrowUp'&&cur){e.preventDefault();var p=cur.parentElement;if(ok(p)){trail.push(cur);cur=p;show();}}
else if(e.key==='ArrowDown'&&cur){e.preventDefault();var c=trail.pop();if(c){cur=c;show();}}
}
var ev=['mousedown','mouseup','pointerdown','pointerup','auxclick','dblclick','contextmenu'];
ev.forEach(function(t){document.addEventListener(t,block,true);});
document.addEventListener('mousemove',move,true);
document.addEventListener('click',click,true);
document.addEventListener('keydown',key,true);
W.stop=function(picked){
ev.forEach(function(t){document.removeEventListener(t,block,true);});
document.removeEventListener('mousemove',move,true);
document.removeEventListener('click',click,true);
document.removeEventListener('keydown',key,true);
box.remove();bar.remove();window.__ncWatchPick=null;
if(!picked)post({t:'watchEnd'});
};
})();
""").Replace("@@VISJS@@", VisFn);
}
