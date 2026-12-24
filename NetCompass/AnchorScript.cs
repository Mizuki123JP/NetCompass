using System.Text.Json;

namespace NetCompass;

/// <summary>
/// アンカーを打った場所に出す目印（ページ側スクリプト）。
///  ・青い「⚓」の丸と、青い縦線を、アンカーの要素の左に出す（ページの DOM には触らず、Shadow DOM の上に重ねる）
///  ・スクロールや大きさの変化に合わせて動く。印刷には出さない
///  ・アンカーの要素は、打ったときの「タグ + 文章 + 位置」で探す（OpenAnchor と同じ）。遅れて読み込まれる内容も、しばらく探し続ける
/// </summary>
internal static class AnchorScript
{
    /// <summary>このページのアンカーの目印を出す（仕組みが入っていれば、一覧だけ更新する）</summary>
    public static string Apply(IReadOnlyList<Anchor> list, string syncFind)
    {
        var data = list.Select(a => new { id = a.Id, text = a.Text, tag = a.Tag, y = a.Y, name = a.Name, ratio = a.Ratio, quote = a.Quote, prefix = a.Prefix, off = a.Off, missing = a.Missing });
        return Js.Replace("__TEXTPOS__", TextPos).Replace("__FIND__", syncFind)
            + "window.__ncAnchor&&window.__ncAnchor.load(" + JsonSerializer.Serialize(data) + ",{ticks:" + (App.Settings.Data.AnchorTicks ? "true" : "false") + "});";
    }

    /// <summary>
    /// アンカーを打つ・開くスクリプトで共通の部品（SyncFind のあとに置く。el を使う）。
    ///  ・fixedUp: 画面に貼り付いた（fixed / sticky）要素を探す。固定ヘッダーなどをアンカーにしないため
    ///  ・inset: 画面の上端に被さっている固定ヘッダーの高さ。アンカーの位置を、ヘッダーの下に出すため
    ///  ・blockOf / isBox: 文字の上の a・span などの行内要素から、段落・箇条書きの1項目・見出し・表のセルなどの「ひとかたまり」へ上がる。
    ///    ul・table・ほかの要素を並べるだけの div など、入れ物にすぎない要素は選ばない（箇条書きの先頭や、変な位置に打たれないように）。
    ///    段落などを中に持つ要素は、自分自身の文字の行がその高さにあるときだけ選び、大きすぎる箱（画面の高さの1.2倍より高い）は選ばない
    /// </summary>
    internal const string Helpers = """
        const norm = t => t.trim().replace(/\s+/g, ' ');
        const fixedUp = e => {
          for (let n = e; n && n.nodeType === 1 && n !== document.documentElement; n = n.parentElement) {
            const p = getComputedStyle(n).position;
            if ((p === 'fixed' || p === 'sticky') && n !== el && !n.contains(el)) return n;
          }
          return null;
        };
        const inset = () => {
          let b = 0;
          for (const fx of [0.5, 0.2, 0.8])
            for (const e of document.elementsFromPoint(innerWidth * fx, 3)) {
              const f = fixedUp(e);
              if (!f) continue;
              const r = f.getBoundingClientRect();
              if (r.height > 0 && r.bottom < innerHeight * 0.4) b = Math.max(b, r.bottom);
            }
          return b;
        };
        const blockOf = e => {
          while (e && e !== document.body && /^(inline|ruby)/.test(getComputedStyle(e).display)) e = e.parentElement;   // ルビ（display: ruby / ruby-base / ruby-text）も行内の要素。青空文庫のように本文がルビだらけの1つの箱でも、その箱まで上がれるように
          return e;
        };
        const isBox = (e, x, y) => {
          if (!e || e === document.body || e === document.documentElement || e === el) return false;
          if (!norm(e.textContent)) return false;
          if (/^(ul|ol|dl|table|thead|tbody|tfoot|tr|colgroup|select|menu)$/.test(e.localName)) return false;
          let blocks = 0;
          for (const c of e.children) {
            const d = getComputedStyle(c).display;
            if (d !== 'none' && d !== 'contents' && !/^(inline|ruby)/.test(d)) blocks++;
          }
          if (blocks === 0) return true;
          // 段落などを中に持つ入れ物は、その要素自身の文字の行が、探している高さにあるときだけ選ぶ
          // （節や記事をまるごと包んだ大きな箱を選んでしまうと、箱の中の別の行に目印が出てしまう）
          if (e.getBoundingClientRect().height > innerHeight * 1.2) return false;
          for (const n of e.childNodes) {
            if (n.nodeType !== 3 || !n.textContent.trim()) continue;
            const rg = document.createRange();
            rg.selectNodeContents(n);
            for (const q of rg.getClientRects()) if (y >= q.top - 4 && y <= q.bottom + 4) return true;
          }
          return false;
        };
        """;

    /// <summary>
    /// 右クリックした瞬間に、ページ側で「どの要素の、どの位置か」を控える小さなスクリプト（ページの読み込み時に入れる）。
    /// 画面の拡大率（DPI・ページの拡大）の換算や、メニューを出している間のスクロール・レイアウトのずれに左右されず、
    /// 右クリックした要素そのものにアンカーを打つため（要素の中の位置で覚えるので、動いても追いかけられる）。
    /// 右クリックした文字の位置（caret）も、このとき一緒に控える
    /// </summary>
    internal const string ContextHook = """
        (function(){if(window!==window.top)return;
        window.addEventListener('contextmenu',function(e){
          try{
            var t=e.target;
            if(t&&t.hasAttribute&&t.hasAttribute('data-netcompass-anchor')){e.stopImmediatePropagation();return;}
            if(t&&t.nodeType!==1)t=t.parentElement;
            if(!t)return;
            var r=t.getBoundingClientRect(),cn=null,co=0;
            try{
              var cr=document.caretRangeFromPoint?document.caretRangeFromPoint(e.clientX,e.clientY):null;
              if(cr){cn=cr.startContainer;co=cr.startOffset;}
              else if(document.caretPositionFromPoint){var cp=document.caretPositionFromPoint(e.clientX,e.clientY);if(cp){cn=cp.offsetNode;co=cp.offset;}}
            }catch(_){}
            window.__ncCtxAnchor={el:t,dx:e.clientX-r.left,dy:e.clientY-r.top,cn:cn,co:co,t:Date.now()};
          }catch(_){}
        },true);
        // マウスが最後にあった場所（画面に対する割合）。Alt+K で、マウスがページの外にあるときに使う
        window.addEventListener('mousemove',function(e){
          try{if(innerWidth>0&&innerHeight>0)window.__ncMouse={fx:e.clientX/innerWidth,fy:e.clientY/innerHeight};}catch(_){}
        },{capture:true,passive:true});})();
        """;

    /// <summary>
    /// 文字の位置で、アンカーを覚える・探すための部品（Helpers のあと、または Js の中に置く。el は使わない）。
    ///  ・ncFlat: 要素の中の文字（ルビの小さな文字・script・style は除く）を1本につなげる
    ///  ・ncAt / ncRect: つないだ文字の中の位置から、文字ノードと、画面の中の四角を求める
    ///  ・ncFind: 「直前の文字 + 打った位置の文字」を探す。見つからなければ、打った位置の文字だけ、その先頭だけ、と範囲を緩めて探す
    ///  ・ncBlock: 文字ノードから、段落・1項目・見出しなどの「ひとかたまり」へ上がる
    /// ウィンドウの幅や文字の大きさが変わって折り返しが変わっても、同じ文の位置に戻れる
    /// </summary>
    internal const string TextPos = """
        const ncFlat = e => {
          const nodes = [], tw = document.createTreeWalker(e, 4);
          let s = '', n;
          while ((n = tw.nextNode())) {
            const v = n.nodeValue, p = n.parentElement;
            if (!v || !p || p.closest('rt,rp,script,style,noscript,template')) continue;
            nodes.push({ n, st: s.length });
            s += v;
            if (s.length > 400000) break;
          }
          return { s, nodes };
        };
        const ncAt = (f, idx) => {
          let lo = 0, hi = f.nodes.length - 1;
          if (hi < 0 || idx < 0) return null;
          while (lo < hi) { const m = (lo + hi + 1) >> 1; if (f.nodes[m].st <= idx) lo = m; else hi = m - 1; }
          const x = f.nodes[lo], o = idx - x.st;
          return o < x.n.nodeValue.length ? { n: x.n, o } : null;
        };
        const ncRect = (f, idx) => {
          for (let k = 0; k < 8; k++) {   // 改行や空白は大きさが無いので、少し先の文字で代わりにする
            const L = ncAt(f, idx + k);
            if (!L || !L.n.isConnected) return null;
            const rg = document.createRange();
            try { rg.setStart(L.n, L.o); rg.setEnd(L.n, L.o + 1); } catch (x) { return null; }
            for (const q of rg.getClientRects()) if (q.width > 0 && q.height > 0) return q;
          }
          return null;
        };
        const ncFind = (f, a) => {
          const pre = a.prefix || '', q = a.quote || '';
          if (!q) return -1;
          for (const [p, t] of [[pre, q], ['', q], ['', q.slice(0, 16)]]) {
            if (!t) continue;
            const needle = p + t, want = (a.off >= 0 ? a.off : 0) - p.length;
            let best = -1, bd = Infinity, i = -1, c = 0;
            while (c++ < 3000 && (i = f.s.indexOf(needle, i + 1)) >= 0) {
              const d = Math.abs(i - want);
              if (d < bd) { bd = d; best = i; }
            }
            if (best >= 0) return best + p.length;
          }
          return -1;
        };
        const ncBlock = n => {
          let e = n.nodeType === 1 ? n : n.parentElement;
          while (e && e !== document.body && /^(inline|ruby)/.test(getComputedStyle(e).display)) e = e.parentElement;
          return e;
        };
        """;

    private const string Js = """
(function(){
if(window.__ncAnchor||!document.documentElement)return;
var A=window.__ncAnchor={ticks:false,list:[],els:[],lost:[],ln:[],ix:[],fl:[],gp:[],rep:[],marks:[],tries:0,timer:0,raf:0,sc:null};
var host=document.createElement('div');
host.setAttribute('data-netcompass-anchor','');
host.style.cssText='all:initial;display:block;position:fixed;left:0;top:0;width:0;height:0;overflow:visible;z-index:2147483500;pointer-events:none;';
var sh=host.attachShadow({mode:'closed'});
var st=document.createElement('style');
st.textContent='.b{position:fixed;box-sizing:border-box;width:8px;height:8px;border-radius:50%;background:#3A6FD8;box-shadow:0 0 0 1px rgba(255,255,255,.7);pointer-events:auto}'
 +'.t{position:fixed;box-sizing:border-box;width:10px;height:4px;border-radius:1px;background:#3A6FD8;box-shadow:0 0 0 1px rgba(255,255,255,.8);pointer-events:none;display:none}'
 +'@media print{.b,.t{display:none!important}}';
sh.appendChild(st);
var layer=document.createElement('div');sh.appendChild(layer);
function attach(){if(!host.isConnected&&document.documentElement)document.documentElement.appendChild(host);}
attach();

function norm(s){return (s||'').trim().replace(/\s+/g,' ');}
__TEXTPOS__
function scroller(){
  try{return (function(){
__FIND__
    return el;
  })();}catch(e){return null;}
}
function pos(e,sc){
  var top=sc===document.scrollingElement?0:sc.getBoundingClientRect().top;
  return e.getBoundingClientRect().top-top+sc.scrollTop;
}
// アンカーの要素を探す。まず「タグ + 文章 + 位置」、その中で打った位置の文字（quote）も探す。
// 要素が無い・文字が見つからないとき（ページの内容が変わったとき）は、late のあと、ページ全体から文字だけで探し直す
function find(i,sc,late){
  var a=A.list[i],best=null,bd=0;
  A.ix[i]=-1;A.fl[i]=null;
  if(a.text&&a.tag){
    var c=document.getElementsByTagName(a.tag);
    for(var k=0;k<c.length;k++){
      var e=c[k];
      if(norm(e.textContent).indexOf(a.text)!==0)continue;
      var d=Math.abs(pos(e,sc)-a.y);
      if(!best||d<bd){best=e;bd=d;}
    }
  }
  if(best&&a.quote){var f=ncFlat(best),j=ncFind(f,a);if(j>=0){A.ix[i]=j;A.fl[i]=f;}}
  if(a.quote&&A.ix[i]<0&&late&&document.body){
    var fb=ncFlat(document.body),kk=ncFind(fb,a);
    if(kk>=0){var L=ncAt(fb,kk),b2=L?ncBlock(L.n):null;if(b2){best=b2;A.ix[i]=kk;A.fl[i]=fb;}}
  }
  return best;
}

// 打った高さに一番近い「文字の行」の真ん中（要素の上端からの距離）。文字の位置（quote）が無い古いアンカー用。大きさが変わったときだけ計算し直す
function lineOff(i,e,r){
  var c=A.ln[i],rt=A.list[i].ratio;
  if(c&&c.w===r.width&&c.h===r.height)return c;
  var want=r.height*Math.max(rt,0),best=null,bd=1e9,rs=[];
  try{   // 本文の文字（ルビの小さな文字は除く）の行を集める。ルビの行が混ざると、打った行より上にずれるため
    var tw=document.createTreeWalker(e,4,null),tn,cnt=0,rg=document.createRange();
    while((tn=tw.nextNode())&&cnt<30000){
      cnt++;
      var pe=tn.parentElement;
      if(!pe||!tn.nodeValue||!tn.nodeValue.trim())continue;
      if(pe.closest&&pe.closest('rt,rp'))continue;
      rg.selectNodeContents(tn);
      var ql=rg.getClientRects();
      for(var j=0;j<ql.length;j++)rs.push(ql[j]);
    }
  }catch(x){}
  if(!rs.length){try{var rg2=document.createRange();rg2.selectNodeContents(e);rs=rg2.getClientRects();}catch(x){}}
  for(var k=0;k<rs.length;k++){
    var q=rs[k];
    if(q.width<1||q.height<4||q.height>80)continue;   // 入れ子の箱（行ではないもの）は除く
    var m=(q.top+q.bottom)/2-r.top,d=Math.abs(m-want);
    if(d<bd){bd=d;best=m;}
  }
  if(best===null)best=Math.min(r.height/2,12);
  var li=false;try{li=getComputedStyle(e).display==='list-item';}catch(x){}
  return A.ln[i]={w:r.width,h:r.height,off:best,gap:li?30:18};   // 箇条書きは、行頭の「・」をよけて左に置く
}
function gapOf(i,e){
  if(A.gp[i]===undefined){var li=false;try{li=getComputedStyle(e).display==='list-item';}catch(x){}A.gp[i]=li?30:18;}
  return A.gp[i];
}
A.paint=function(){
  var vh=innerHeight;
  for(var i=0;i<A.list.length;i++){
    var a=A.list[i],m=A.marks[i],e=A.els[i],cy,left,ok=false;
    if(e&&e.isConnected){
      var r=e.getBoundingClientRect();
      if(r.width||r.height){
        // 打った文字（quote）が見つかっていれば、その文字の行の真ん中。無ければ、要素の中の割合（古いアンカーは、要素の一番上の行）
        var q=null,gap;
        if(A.ix[i]>=0&&A.fl[i])q=ncRect(A.fl[i],A.ix[i]);
        if(q){cy=(q.top+q.bottom)/2;gap=gapOf(i,e);}
        else{var ln=lineOff(i,e,r);cy=r.top+ln.off;gap=ln.gap;}
        left=r.left-gap+18;ok=true;
      }
    }else if(A.sc&&(!a.text||A.tries>=24)){
      // 要素が見つからないとき（文章の無い位置など）は、打ったときの縦の位置に出す
      var sc=A.sc,bx0=sc===document.scrollingElement?{top:0,left:0}:sc.getBoundingClientRect();
      cy=bx0.top+a.y-sc.scrollTop+9;left=bx0.left+34;ok=true;
    }
    if(!ok||cy<8||cy>vh-8){m.b.style.display='none';continue;}
    m.b.style.cssText='display:block;left:'+Math.max(2,left-18)+'px;top:'+(cy-4)+'px;';
  }
  A.paintTicks();
};
// スクロールバーのわきの目印：ページ全体の長さの中で、アンカーがどのあたりにあるか（スクロールで動かず、ページの長さが変わったときに合わせ直す）
A.paintTicks=function(){
  if(!A.ticks)return;
  var sc=A.sc||scroller(),root=!sc||sc===document.scrollingElement,i,m;
  var de=document.documentElement;
  var total=root?de.scrollHeight:sc.scrollHeight,vh=root?innerHeight:sc.clientHeight;
  if(!(total>vh+8)){for(i=0;i<A.marks.length;i++)if(A.marks[i].t)A.marks[i].t.style.display='none';return;}
  var bx=root?{top:0,left:0}:sc.getBoundingClientRect();
  var barW=root?(innerWidth-de.clientWidth):(sc.offsetWidth-sc.clientWidth);
  var padY=barW>0?17:0,trackTop=bx.top+padY,trackH=Math.max(1,vh-padY*2);
  var left=(root?de.clientWidth:bx.left+sc.clientWidth)-12;
  for(i=0;i<A.list.length;i++){
    m=A.marks[i];if(!m||!m.t)continue;
    var e=A.els[i],y=(e&&e.isConnected&&sc)?pos(e,sc):A.list[i].y;
    var f=Math.min(1,Math.max(0,y/total));
    m.t.style.cssText='display:block;left:'+left+'px;top:'+(trackTop+f*trackH-2)+'px;';
  }
};
A.draw=function(){
  if(A.raf)return;
  A.raf=requestAnimationFrame(function(){A.raf=0;A.paint();});
};
// 位置が見つかったか・見つからなかったかを、アプリに知らせる（一覧の「⚠」のため）。いま記録されている状態と同じなら知らせない
A.report=function(i,ok){
  var a=A.list[i];
  if(A.rep[i]===ok||!a.id)return;
  A.rep[i]=ok;
  if(ok===!a.missing)return;
  try{window.chrome.webview.postMessage({t:'anchorState',id:a.id,ok:ok});}catch(x){}
};
A.tick=function(){
  if(!A.list.length)return;
  attach();
  var need=false,i;
  for(i=0;i<A.list.length;i++){
    var e=A.els[i];
    if(e&&e.isConnected)continue;
    if(e){A.els[i]=null;A.lost[i]=true;}   // ページが組み直されて、要素が無くなった
    if(A.tries<24||A.lost[i]){
      if(!need){A.sc=scroller();need=true;}
      if(A.sc){A.els[i]=find(i,A.sc,A.tries>=6||A.lost[i]);if(A.els[i]){A.lost[i]=false;A.report(i,true);}}
    }
  }
  A.tries++;
  if(A.tries===24){   // 探し始めて約12秒たったら、ゆっくり見張るだけにする。それでも見つからないものは、切れているとして知らせる
    clearInterval(A.timer);A.timer=setInterval(A.tick,3000);
    for(i=0;i<A.list.length;i++)if(!A.els[i]&&A.list[i].text)A.report(i,false);
  }
  A.draw();
};
A.load=function(list,opts){
  A.ticks=!!(opts&&opts.ticks);
  A.list=list||[];A.els=[];A.lost=[];A.ln=[];A.ix=[];A.fl=[];A.gp=[];A.rep=[];A.tries=0;A.sc=null;A.marks=[];
  layer.textContent='';
  A.list.forEach(function(a){
    var b=document.createElement('div');b.className='b';b.style.display='none';
    layer.appendChild(b);
    var mk={b:b};
    if(A.ticks){var t=document.createElement('div');t.className='t';layer.appendChild(t);mk.t=t;}
    A.marks.push(mk);
  });
  clearInterval(A.timer);A.timer=0;
  if(A.list.length){A.tick();A.timer=setInterval(A.tick,500);}
};
// 画面の (fx, fy)（幅・高さに対する割合）に、すでに打ったアンカーがあれば、その id を返す（無ければ空）。
// 目印の点の高さの上下14px以内で、点の少し左から、その段落・1項目の右端までを「アンカーのあるところ」とする
A.hitAt=function(fx,fy){
  var x=fx*innerWidth,y=fy*innerHeight,bestId='',bd=1e9;
  for(var i=0;i<A.list.length;i++){
    var m=A.marks[i];
    if(!m||m.b.style.display==='none')continue;
    var q=m.b.getBoundingClientRect();
    if(!q.width)continue;
    var cx=q.left+q.width/2,cy=q.top+q.height/2,e=A.els[i],right=cx+240;
    if(e&&e.isConnected){var r=e.getBoundingClientRect();if(r.width)right=Math.max(cx+24,r.right+4);}
    var d=Math.abs(y-cy);
    if(d<=14&&x>=cx-20&&x<=right&&d<bd){bd=d;bestId=A.list[i].id||'';}
  }
  return bestId;
};
window.addEventListener('scroll',A.draw,{capture:true,passive:true});
window.addEventListener('resize',A.draw,{passive:true});
})();
""";
}
