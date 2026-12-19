namespace NetCompass;

/// <summary>
/// 「MiniViewで再生」用：ページの中の動画プレーヤーだけを、ウィンドウいっぱいに見せるスクリプト。
/// ・再生中の &lt;video&gt;（無ければ最大のもの。動画サイトの埋め込み iframe も対象）を選び、操作バーを含むプレーヤー部分だけを表示する
/// ・動画はウィンドウに収まるように拡大縮小し、縦横比は保つ（余った部分は黒帯）。元のページの大きさに引きずられない
/// ・ページは作り替えず、CSS で「ほかを隠す＋プレーヤーを画面全体に固定」するだけなので、再生位置は途切れず、元に戻せば元のページに戻る
/// ・何度呼んでも同じ結果になる（Apply を定期的に呼び、YouTube の次の動画などページ内の切り替わりにも追従する）
/// </summary>
internal static class VideoOnlyScript
{
    /// <summary>動画（または動画サイトの iframe）の選び方と、プレーヤー部分の求め方（Detect・Apply・Aspect で共通）</summary>
    private const string Common = """
var d=document,r=d.documentElement;
var CTL='.ytp-chrome-bottom,[role="slider"],input[type="range"],[class*="seek" i],[class*="progress" i],[class*="control" i],[class*="slider" i]';
function A(e){try{var b=e.getBoundingClientRect();return Math.max(0,b.width)*Math.max(0,b.height);}catch(x){return 0;}}
function playing(v){return !!v&&v.tagName==='VIDEO'&&!v.paused&&!v.ended;}
function pick(){
var best=null,bs=0,vs=d.querySelectorAll('video'),i;
for(i=0;i<vs.length;i++){var v=vs[i],a=A(v);if(a<2500)continue;
var s=a+((!v.paused&&!v.ended&&v.readyState>1)?1e9:0);if(s>bs){bs=s;best=v;}}
if(best)return best;
var fs=d.querySelectorAll('iframe');
for(i=0;i<fs.length;i++){var f=fs[i],a2=A(f);if(a2<40000)continue;
if(!/youtube|youtu\.be|vimeo|dailymotion|nicovideo|twitch|player|embed|video/i.test(f.src||''))continue;
if(a2>bs){bs=a2;best=f;}}
return best;
}
function shell(t){
if(t.tagName!=='VIDEO')return t;
var ta=A(t),p=t.parentElement,q;
for(q=p;q&&q!==d.body&&q!==r;q=q.parentElement){
var qa=A(q);
if(qa>ta*1.6)break;
try{if(q.querySelector(CTL))return q;}catch(x){}
}
var el=t;p=t.parentElement;
while(p&&p!==d.body&&p!==r){var pa=A(p);if(pa>ta*1.3||pa<ta*0.9)break;el=p;p=p.parentElement;}
return el;
}
function clear(){
var st=d.getElementById('__ncVideoCss');if(st)st.remove();
Array.prototype.forEach.call(d.querySelectorAll('[data-nc-v],[data-nc-va],[data-nc-vc],[data-nc-vv]'),function(n){
n.removeAttribute('data-nc-v');n.removeAttribute('data-nc-va');n.removeAttribute('data-nc-vc');n.removeAttribute('data-nc-vv');});
}
""";

    /// <summary>このページに動画があるか（結果は "yes" / "no"）。何も変更しない</summary>
    public const string Detect = "(function(){try{" + Common + "return pick()?'yes':'no';}catch(x){return 'no';}})();";

    /// <summary>動画プレーヤーだけを見せる（結果は "ok" / "no"。動画が無ければ元のページ表示に戻して "no"）</summary>
    public const string Apply = "(function(){try{" + Common + """
if(!r)return 'no';
function rs(f){try{var k=window.innerWidth+'x'+window.innerHeight;if(f||window.__ncVK!==k){window.__ncVK=k;window.dispatchEvent(new Event('resize'));}}catch(x){}}
function go(){
var cur=d.querySelector('[data-nc-v]'),t;
if(cur){
var cv=cur.tagName==='VIDEO'?cur:cur.querySelector('video');
if(playing(cv))return 'ok';
t=pick();
if(!t){if(cv||cur.tagName==='IFRAME')return 'ok';clear();return 'no';}
if(!playing(t)||cur.contains(t))return 'ok';
}else{t=pick();}
if(!t){clear();return 'no';}
var el=shell(t);
clear();
el.setAttribute('data-nc-v','1');
var p;
for(p=el.parentElement;p&&p!==r;p=p.parentElement)p.setAttribute('data-nc-va','1');
if(t!==el){
t.setAttribute('data-nc-vv','1');
for(p=t.parentElement;p&&p!==el;p=p.parentElement)p.setAttribute('data-nc-vc','1');
}
var st=d.createElement('style');st.id='__ncVideoCss';
st.textContent='html,body{overflow:hidden!important;background:#000!important;}'
+'body *:not([data-nc-v]):not([data-nc-v] *){visibility:hidden!important;}'
+'[data-nc-v]{visibility:visible!important;}'
+'[data-nc-va]{transform:none!important;filter:none!important;perspective:none!important;contain:none!important;will-change:auto!important;backdrop-filter:none!important;}'
+'[data-nc-vc]{position:absolute!important;left:0!important;top:0!important;right:auto!important;bottom:auto!important;width:100%!important;height:100%!important;max-width:none!important;max-height:none!important;margin:0!important;padding:0!important;transform:none!important;}'
+'[data-nc-vv]{position:absolute!important;left:0!important;top:0!important;right:auto!important;bottom:auto!important;width:100%!important;height:100%!important;max-width:none!important;max-height:none!important;margin:0!important;padding:0!important;transform:none!important;object-fit:contain!important;background:#000!important;}'
+'[data-nc-v]{position:fixed!important;left:0!important;top:0!important;right:auto!important;bottom:auto!important;width:100vw!important;height:100vh!important;max-width:none!important;max-height:none!important;margin:0!important;padding:0!important;border:0!important;z-index:2147483647!important;transform:none!important;background:#000!important;}';
r.appendChild(st);
return 'new';
}
var res=go();
if(res==='new'){rs(true);return 'ok';}
if(res==='ok')rs(false);
return res;
}catch(x){return 'no';}})();
""";

    /// <summary>
    /// 動画の縦横比（結果は "幅:高さ"、動画が無ければ "no"）。ウィンドウを動画の形に合わせるために使う。
    /// 動画の中身の大きさがまだ分からないとき・埋め込み iframe のときは "16:9"
    /// </summary>
    public const string Aspect = "(function(){try{" + Common + """
var cur=d.querySelector('[data-nc-v]');
var cv=cur?(cur.tagName==='VIDEO'?cur:cur.querySelector('video')):null;
var t=cv||pick();
if(!t)return 'no';
if(t.tagName==='VIDEO'&&t.videoWidth>0&&t.videoHeight>0)return t.videoWidth+':'+t.videoHeight;
return '16:9';
}catch(x){return 'no';}})();
""";

    /// <summary>動画だけの表示を元に戻す</summary>
    public const string Remove = "(function(){try{" + Common + "clear();}catch(x){}})();";
}
