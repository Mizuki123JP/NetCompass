using System.Text.Json;

namespace NetCompass;

/// <summary>
/// 「ページ内ハイライト」のページ側スクリプト。選んだ文字に、色付きのマーカーを引く。
///  ・場所は「選んだ文字と、その前後の文字」で覚える（空白・改行の違いは無視して探す）ので、ページが多少変わっても引き直せる
///  ・ふつうのページ：CSS Custom Highlight API で描く。ページの HTML は書き換えないので、ページの動作を壊さない
///  ・リーダーモード：本文を NetCompass が組み直しているので、&lt;mark&gt; で包んで描く（ReaderScript から reader() が呼ばれる）
///  ・変更があるたびに、そのページのハイライト一覧を C# 側へ送って保存する（t:'hlSave'）。保存は HighlightStore（メモと同じ仕組み）
/// </summary>
public static class HighlightScript
{
    /// <summary>ハイライトの仕組みをページに入れて、key のページのハイライトを表示する（入れてあれば表示だけ更新）</summary>
    public static string Apply(string key, IReadOnlyList<HighlightData> items)
    {
        var colors = HighlightStore.Colors.ToDictionary(c => c.Key, c => new[] { c.Back, c.Edge });
        var names = HighlightStore.Colors.ToDictionary(c => c.Key, c => c.Name);
        return "window.__ncHlCfg=" + JsonSerializer.Serialize(new { colors, names, metro = ThemeManager.IsMetro }) + ";"
            + Js
            + "window.__ncHl&&window.__ncHl.load(" + JsonSerializer.Serialize(key) + "," + JsonSerializer.Serialize(items) + ");"
            + SetPalette(App.Settings.Data.HighlightPalette);
    }

    /// <summary>文字を選んだときの色パレットを、出す／出さないに切り替える（開いているページへ送る）</summary>
    public static string SetPalette(bool on) =>
        "window.__ncHl&&(window.__ncHl.palette=" + (on ? "true" : "false") + ");";

    /// <summary>選択中の文字にマーカーを引く。結果は "ok" / "none"（選択がない）/ "long" / "max" / "err"。
    /// color が null なら最後に使った色。fallbackText は、ページ側で選択範囲が取れないとき（リーダーモードなど）に、その文字列を探すために使う</summary>
    public static string Add(string? color, string? fallbackText = null) =>
        "window.__ncHl?window.__ncHl.add(" + JsonSerializer.Serialize(color) + "," + JsonSerializer.Serialize(fallbackText) + "):'none';";

    /// <summary>Alt+H：選んだ範囲がすでにハイライトなら解除、そうでなければ引く。結果は "ok" / "del"（解除した）/ "none" / "long" / "max" / "err"</summary>
    public static string Toggle(string? color, string? fallbackText = null) =>
        "window.__ncHl?window.__ncHl.toggle(" + JsonSerializer.Serialize(color) + "," + JsonSerializer.Serialize(fallbackText) + "):'none';";

    /// <summary>ハイライトの操作（color：色を変える / del：削除 / delAll：このページのすべて）</summary>
    public static string Command(string? id, string name, string? value = null) =>
        "window.__ncHl&&window.__ncHl.cmd(" + JsonSerializer.Serialize(id) + "," + JsonSerializer.Serialize(name) + ","
        + JsonSerializer.Serialize(value) + ");";

    /// <summary>右クリックした位置にあるハイライト（{hit: id, color: 色}。無ければ null）を調べる</summary>
    public const string Context = "window.__ncHl?window.__ncHl.ctx():null";

    private const string Js = """
(function(){
if(window.__ncHl||!document.documentElement)return;
var C=window.__ncHlCfg||{colors:{}};
var COLORS=C.colors||{};
var MAXN=500,MAXT=5000,CTX=32,MAXLEN=3000000;
var H=window.__ncHl={key:null,list:[],cont:null,rroot:null,sheet:null,hls:{},timer:0,mo:null,moT:0,watching:false,tries:0,hit:null,hitT:0,lastSel:null,lastSelT:0,lastColor:'yellow',painted:false,palette:false};
function post(o){try{o.src=location.href;window.__ncPost(JSON.stringify(o));}catch(_){}}
function newId(){return Date.now().toString(36)+Math.random().toString(36).slice(2,8);}

// 空白（JavaScript の \s と同じ範囲）。空白・改行の違いは無視して文字列を探す
function isWs(c){return c===32||(c>=9&&c<=13)||c===0xA0||c===0x1680||(c>=0x2000&&c<=0x200A)||c===0x2028||c===0x2029||c===0x202F||c===0x205F||c===0x3000||c===0xFEFF;}
var SKIP={SCRIPT:1,STYLE:1,NOSCRIPT:1,TEMPLATE:1,TEXTAREA:1,IFRAME:1,SELECT:1,OPTION:1,OBJECT:1,CANVAS:1,SVG:1};
function supported(){return typeof Highlight!=='undefined'&&window.CSS&&CSS.highlights&&typeof CSSStyleSheet!=='undefined';}

// ───────── ページの文字を、1本の文字列にまとめる ─────────
// text：すべての文字をつなげたもの / ntext：そこから空白を除いたもの
// map：ntext の n 文字目が text の何文字目か / cnt：text の i 文字目より前にある、空白でない文字の数
function allowed(p,cont,vis){
  for(var el=p;el;el=el.parentElement){
    if(SKIP[(el.tagName||'').toUpperCase()])return false;
    if(el.hasAttribute&&el.hasAttribute('data-netcompass-memo'))return false;
    if(el===cont)break;
  }
  if(vis&&p.checkVisibility){try{if(!p.checkVisibility({checkVisibilityCSS:true,visibilityProperty:true}))return false;}catch(e){}}
  return true;
}
function collect(cont,vis){
  var nodes=[],starts=[],parts=[],len=0,cache=new Map(),idx=new Map();
  var w=document.createTreeWalker(cont,4/*NodeFilter.SHOW_TEXT*/,null),n;
  while((n=w.nextNode())){
    var p=n.parentElement;if(!p)continue;
    var ok=cache.get(p);
    if(ok===undefined){ok=allowed(p,cont,vis);cache.set(p,ok);}
    if(!ok)continue;
    var v=n.nodeValue;if(!v)continue;
    idx.set(n,nodes.length);nodes.push(n);starts.push(len);parts.push(v);len+=v.length;
    if(len>MAXLEN)break;
  }
  var text=parts.join('');
  var map=new Int32Array(len),cnt=new Int32Array(len+1),m=0;
  for(var i=0;i<len;i++){cnt[i]=m;if(!isWs(text.charCodeAt(i))){map[m]=i;m++;}}
  cnt[len]=m;
  return{nodes:nodes,starts:starts,idx:idx,text:text,ntext:text.replace(/\s+/g,''),map:map,cnt:cnt};
}

// DOM の位置（ノードと文字位置）→ text の何文字目か
function offOf(flat,node,off){
  var i=flat.idx.get(node);
  if(i!==undefined&&node.nodeType===3)return flat.starts[i]+Math.min(off,node.nodeValue.length);
  var t=document.createRange();
  try{t.setStart(node,off);}catch(e){return -1;}
  t.collapse(true);
  var lo=0,hi=flat.nodes.length;
  try{
    while(lo<hi){var mid=(lo+hi)>>1;if(t.comparePoint(flat.nodes[mid],0)>=0)hi=mid;else lo=mid+1;}
  }catch(e){return -1;}
  return lo<flat.nodes.length?flat.starts[lo]:flat.text.length;
}
// text の何文字目か → DOM の位置。end=true のときは「その文字の直後」の位置
function posOf(flat,off,end){
  var o=end?off-1:off,lo=0,hi=flat.nodes.length-1,r=-1;
  while(lo<=hi){var mid=(lo+hi)>>1;if(flat.starts[mid]<=o){r=mid;lo=mid+1;}else hi=mid-1;}
  if(r<0)return null;
  var d=off-flat.starts[r];
  if(d<0||d>flat.nodes[r].nodeValue.length)return null;
  return[flat.nodes[r],d];
}

// ───────── 選んだ文字 ↔ 保存する形 ─────────
function mk(flat,s,e,color,id,created){
  var t=flat.text;
  while(s<e&&isWs(t.charCodeAt(s)))s++;
  while(e>s&&isWs(t.charCodeAt(e-1)))e--;
  if(e<=s)return null;
  var ns=flat.cnt[s],ne=flat.cnt[e];
  if(ne<=ns)return null;
  return{id:id,color:color,text:t.slice(s,e).replace(/\s+/g,' '),
    pre:flat.ntext.slice(Math.max(0,ns-CTX),ns),suf:flat.ntext.slice(ne,ne+CTX),
    created:created||Date.now(),s:s,e:e,ok:true,r:null};
}
// 保存してあるハイライトを、いまのページから探す。同じ文字列が複数あれば、前後の文字がいちばん合うもの
function find(flat,it){
  var q=(it.text||'').replace(/\s+/g,'');
  if(!q)return null;
  var nt=flat.ntext,pre=it.pre||'',suf=it.suf||'',best=-1,bs=-1,i=-1,k=0;
  while((i=nt.indexOf(q,i+1))>=0){
    var sc=0,a,b;
    for(a=0;a<pre.length&&i-1-a>=0&&nt.charCodeAt(i-1-a)===pre.charCodeAt(pre.length-1-a);a++)sc++;
    for(b=0;b<suf.length&&i+q.length+b<nt.length&&nt.charCodeAt(i+q.length+b)===suf.charCodeAt(b);b++)sc++;
    if(sc>bs){bs=sc;best=i;}
    if(sc===pre.length+suf.length)break;
    if(++k>500)break;
  }
  if(best<0)return null;
  return[flat.map[best],flat.map[best+q.length-1]+1];
}
function layout(flat){
  H.list.forEach(function(it){
    var loc=find(flat,it);
    if(loc){it.s=loc[0];it.e=loc[1];it.ok=true;}else it.ok=false;
  });
}

// ───────── 描く ─────────
// ふつうのページ：CSS Custom Highlight API（ページの HTML は書き換えない）
// リーダーモード：本文は NetCompass が組み直したものなので、<mark> で包む
function ensureSheet(){
  if(!supported())return;
  try{
    if(!H.sheet){
      var css='';
      Object.keys(COLORS).forEach(function(k){css+='::highlight(nc-hl-'+k+'){background-color:'+COLORS[k][0]+';color:#1F1F1F;}';});
      var sh=new CSSStyleSheet();sh.replaceSync(css);H.sheet=sh;
    }
    if(Array.prototype.indexOf.call(document.adoptedStyleSheets,H.sheet)<0){
      var a=Array.prototype.slice.call(document.adoptedStyleSheets);a.push(H.sheet);document.adoptedStyleSheets=a;
    }
  }catch(e){}
}
function hlFor(color){
  if(!H.hls[color]){H.hls[color]=new Highlight();CSS.highlights.set('nc-hl-'+color,H.hls[color]);}
  return H.hls[color];
}
function unwrapMarks(){
  if(!H.cont)return;
  var ms=H.cont.querySelectorAll('mark[data-nc-hl]');
  for(var i=0;i<ms.length;i++){
    var m=ms[i],p=m.parentNode;if(!p)continue;
    while(m.firstChild)p.insertBefore(m.firstChild,m);
    p.removeChild(m);p.normalize();
  }
}
function clearPaint(){
  Object.keys(H.hls).forEach(function(k){try{H.hls[k].clear();}catch(e){}});
  unwrapMarks();
  H.list.forEach(function(it){it.r=null;});
}
function wrapAll(flat){
  // 先に、どのノードのどこを包むかを全部決めてから、後ろの位置から順に包む（先に包むと位置がずれるため）
  var segs=new Map();
  H.list.forEach(function(it){
    if(!it.ok)return;
    var lo=0,hi=flat.nodes.length-1,i=-1;
    while(lo<=hi){var mid=(lo+hi)>>1;if(flat.starts[mid]<=it.s){i=mid;lo=mid+1;}else hi=mid-1;}
    if(i<0)i=0;
    for(;i<flat.nodes.length&&flat.starts[i]<it.e;i++){
      var ns=flat.starts[i],nl=flat.nodes[i].nodeValue.length;
      var f=Math.max(it.s,ns)-ns,t=Math.min(it.e,ns+nl)-ns;
      if(t>f){var L=segs.get(flat.nodes[i]);if(!L){L=[];segs.set(flat.nodes[i],L);}L.push({f:f,t:t,it:it});}
    }
  });
  segs.forEach(function(L,node){
    L.sort(function(a,b){return b.f-a.f;});
    var limit=Infinity;
    L.forEach(function(g){
      var t=Math.min(g.t,limit);if(t<=g.f)return;
      var cur=node;
      if(t<cur.nodeValue.length)cur.splitText(t);
      var target=g.f>0?cur.splitText(g.f):cur;
      var m=document.createElement('mark');
      m.setAttribute('data-nc-hl',g.it.id);
      var c=COLORS[g.it.color]||COLORS.yellow||['#FFF176'];
      m.style.backgroundColor=c[0];m.style.color='#1F1F1F';
      target.parentNode.insertBefore(m,target);m.appendChild(target);
      limit=g.f;
    });
  });
}
function paintAll(flat){
  clearPaint();
  if(H.cont){wrapAll(flat);return;}
  if(!supported())return;
  ensureSheet();
  H.list.forEach(function(it){
    if(!it.ok)return;
    var a=posOf(flat,it.s,false),b=posOf(flat,it.e,true);
    if(!a||!b){it.ok=false;return;}
    try{var r=document.createRange();r.setStart(a[0],a[1]);r.setEnd(b[0],b[1]);it.r=r;hlFor(it.color).add(r);}
    catch(e){it.ok=false;}
  });
}
function container(){return H.cont||document.body;}
function refresh(){
  var cont=container();if(!cont)return;
  var flat=collect(cont,!H.cont);
  layout(flat);paintAll(flat);H.painted=true;watch();
}

// ───────── 保存 ─────────
function snapshot(){return H.list.map(function(it){return{id:it.id,color:it.color,text:it.text,pre:it.pre,suf:it.suf,created:it.created||0};});}
function flush(){clearTimeout(H.timer);H.timer=0;if(H.key!=null)post({t:'hlSave',key:H.key,items:snapshot()});}
function save(){clearTimeout(H.timer);H.timer=setTimeout(flush,300);if(!H.list.length)unwatch();else watch();}
window.addEventListener('pagehide',function(){if(H.timer)flush();});
document.addEventListener('visibilitychange',function(){if(document.visibilityState==='hidden'&&H.timer)flush();});

// ───────── ページが後から書き換わったとき ─────────
// 読み込みが遅いページ・あとから本文を差し替えるページでは、見つからなかった（または消えた）ハイライトを引き直す
function stale(it){
  if(!it.ok||!it.r)return true;
  var r=it.r;
  return r.collapsed||!r.startContainer.isConnected||!r.endContainer.isConnected;
}
function recheck(){
  H.moT=0;
  if(H.cont||!H.list.length||H.tries>=40||!document.body)return;
  if(!H.list.some(stale))return;
  H.tries++;
  var flat=collect(document.body,true);
  layout(flat);paintAll(flat);
}
function watch(){
  if(H.watching||H.cont||!H.list.length||!document.body||typeof MutationObserver==='undefined')return;
  if(!H.mo)H.mo=new MutationObserver(function(){if(!H.moT&&!H.cont)H.moT=setTimeout(recheck,800);});
  try{H.mo.observe(document.body,{childList:true,subtree:true,characterData:true});H.watching=true;}catch(e){}
}
function unwatch(){if(H.mo){try{H.mo.disconnect();}catch(e){}}H.watching=false;}
window.addEventListener('load',function(){if(H.list.length&&!H.cont)setTimeout(recheck,300);});
var sheetT=0;
function sheetLoop(){if(!H.list.length){clearInterval(sheetT);sheetT=0;return;}if(!H.cont)ensureSheet();}
function kickSheet(){if(!sheetT&&H.list.length)sheetT=setInterval(sheetLoop,3000);}   // ハイライトがあるあいだだけ回す（無ければ止める）

// 選択範囲が取れないとき（リーダーモードなど）の代わり：選んだ文字列そのものを探す。複数あれば、画面に見えているもの
function byText(flat,txt){
  var q=(txt||'').replace(/\s+/g,'');
  if(!q)return null;
  var nt=flat.ntext,i=-1,first=null,k=0;
  while((i=nt.indexOf(q,i+1))>=0){
    var cand=[flat.map[i],flat.map[i+q.length-1]+1];
    if(!first)first=cand;
    try{
      var a=posOf(flat,cand[0],false),b=posOf(flat,cand[1],true);
      var r=document.createRange();r.setStart(a[0],a[1]);r.setEnd(b[0],b[1]);
      var bb=r.getBoundingClientRect();
      if(bb.bottom>0&&bb.top<window.innerHeight&&bb.right>0&&bb.left<window.innerWidth)return cand;
    }catch(_){}
    if(++k>200)break;
  }
  return first;
}

// ───────── 選択範囲 ─────────
function selObj(){
  var s=null;
  if(H.rroot){try{if(H.rroot.getSelection)s=H.rroot.getSelection();}catch(e){}}
  return s||window.getSelection();
}
function selRange(){
  var s=selObj();if(!s||s.rangeCount===0)return null;
  var r=s.getRangeAt(0),cont=container();if(!cont)return null;
  if(H.rroot&&!cont.contains(r.startContainer)&&s.getComposedRanges){
    try{
      var cr=s.getComposedRanges({shadowRoots:[H.rroot]});
      if(cr&&cr.length){r=document.createRange();r.setStart(cr[0].startContainer,cr[0].startOffset);r.setEnd(cr[0].endContainer,cr[0].endOffset);}
    }catch(e){}
  }
  if(r.collapsed||!cont.contains(r.startContainer)||!cont.contains(r.endContainer))return null;
  return r;
}
function clearSelection(){
  try{var s=selObj();if(s)s.removeAllRanges();}catch(e){}
  try{window.getSelection().removeAllRanges();}catch(e){}
}

// 右クリックした位置にあるハイライト（メニューで「色を変える・削除」を出すため）と、右クリックしたときの選択範囲を覚える
window.addEventListener('contextmenu',function(e){
  H.hitT=Date.now();H.hit=null;H.lastSel=null;
  try{var r=selRange();if(r){H.lastSel=r.cloneRange();H.lastSelT=Date.now();}}catch(_){}
  if(H.cont)return;   // リーダーモードの中は、リーダーモード側の受け取りで調べる（下の reader）
  try{
    var x=e.clientX,y=e.clientY;
    outer:for(var i=H.list.length-1;i>=0;i--){
      var it=H.list[i];if(!it.r)continue;
      var rs=it.r.getClientRects();
      for(var j=0;j<rs.length;j++){var q=rs[j];if(x>=q.left-1&&x<=q.right+1&&y>=q.top-1&&y<=q.bottom+1){H.hit=it.id;break outer;}}
    }
  }catch(_){}
},true);

// ───────── 外から呼ばれる操作 ─────────
function norm(o){
  return{id:String(o.id||newId()),color:COLORS[o.color]?o.color:'yellow',text:String(o.text||''),pre:String(o.pre||''),suf:String(o.suf||''),
    created:+o.created||0,s:0,e:0,ok:false,r:null};
}

H.load=function(key,list){
  if(key===H.key){if(!H.painted)refresh();return;}   // 本文がまだ無い段階で入れた場合は、ここで描く
  if(H.timer)flush();
  H.key=key;H.tries=0;H.lastSel=null;H.painted=false;
  clearPaint();
  H.list=(list||[]).map(norm);kickSheet();
  unwatch();
  refresh();
  try{if(window.__ncReader&&window.__ncReader.isOn&&window.__ncReader.isOn()&&window.__ncReader.hl)window.__ncReader.hl();}catch(e){}
};

// 選択中の文字に、マーカーを引く。戻り値：ok / none（選択がない）/ long / max / err
// fb：選択範囲そのものが取れないときのために、C# 側から渡す「選んだ文字列」（省略できる）
H.add=function(color,fb){
  try{
    color=COLORS[color]?color:(COLORS[H.lastColor]?H.lastColor:'yellow');
    if(H.key==null)return 'err';
    if(H.list.length>=MAXN)return 'max';
    var cont=container();if(!cont)return 'none';
    var r=selRange();
    if(!r&&H.lastSel&&Date.now()-H.lastSelT<120000){
      var ls=H.lastSel;
      if(!ls.collapsed&&cont.contains(ls.startContainer)&&cont.contains(ls.endContainer))r=ls;
    }
    var flat=collect(cont,!H.cont);
    var s=-1,e=-1;
    if(r){s=offOf(flat,r.startContainer,r.startOffset);e=offOf(flat,r.endContainer,r.endOffset);}
    if((s<0||e<=s)&&fb){var mt=byText(flat,fb);if(mt){s=mt[0];e=mt[1];}}
    if(s<0||e<=s)return 'none';
    var n=mk(flat,s,e,color,newId(),Date.now());
    if(!n)return 'none';
    layout(flat);
    // 重なる既存のハイライトの扱い：同じ色はつなげて1つに、違う色は新しい方を優先して、はみ出した部分だけ残す
    var ns=n.s,ne=n.e,absorbed={},changed=true;
    while(changed){
      changed=false;
      H.list.forEach(function(o){
        if(!o.ok||o.color!==color||absorbed[o.id])return;
        if(o.e>=ns&&o.s<=ne){ns=Math.min(ns,o.s);ne=Math.max(ne,o.e);absorbed[o.id]=1;changed=true;}
      });
    }
    if(ns!==n.s||ne!==n.e){var u=mk(flat,ns,ne,color,n.id,n.created);if(u)n=u;}
    if(n.text.length>MAXT)return 'long';
    var out=[],pieces=[];
    H.list.forEach(function(o){
      if(absorbed[o.id])return;
      if(!o.ok||o.e<=n.s||o.s>=n.e){out.push(o);return;}
      var reuse=o.id;
      if(o.s<n.s){var p1=mk(flat,o.s,n.s,o.color,reuse,o.created);if(p1){pieces.push(p1);reuse=newId();}}
      if(o.e>n.e){var p2=mk(flat,n.e,o.e,o.color,reuse,o.created);if(p2)pieces.push(p2);}
    });
    H.list=out.concat(pieces);H.list.push(n);kickSheet();
    H.lastColor=color;
    post({t:'hlColor',color:color});   // 最後に使った色を C# 側にも伝える（右クリックメニューの「すぐハイライト」の色）
    paintAll(flat);
    save();
    clearSelection();
    return 'ok';
  }catch(e){return 'err';}
};

// ───────── 文字を選んだとき、すぐ近くに出す色のパレット（色をクリックするだけでハイライト） ─────────
// 右クリックメニューを開かなくても引ける。ツール →「メモとハイライト」→「選択したときに色パレットを出す」で切り替える（H.palette）。
// パレットはページの文字としては数えない（data-netcompass-memo）。mousedown を止めて、選択範囲を保ったまま押せるようにしている
var P={el:null,t:0};
function pHide(){clearTimeout(P.t);if(P.el)P.el.style.display='none';}
function pBuild(){
  var d=document.createElement('div');
  d.setAttribute('data-netcompass-memo','1');
  var s=d.style;
  s.position='fixed';s.zIndex='2147483647';s.display='none';s.padding='4px';s.margin='0';
  s.background='#ffffff';s.border='1px solid #8a93a6';s.borderRadius='6px';s.boxShadow='0 2px 8px rgba(0,0,0,0.3)';
  s.userSelect='none';s.lineHeight='0';
  if(C.metro){s.border='1px solid #c6c6c6';s.borderRadius='0';s.boxShadow='none';}
  d.addEventListener('mousedown',function(e){e.preventDefault();},true);
  var names=C.names||{};
  Object.keys(COLORS).forEach(function(k){
    var b=document.createElement('button');
    b.type='button';b.title=(names[k]||k)+'でハイライト';b.setAttribute('aria-label',b.title);
    var q=b.style;
    q.width='22px';q.height='22px';q.margin='0 2px';q.padding='0';q.cursor='pointer';
    q.background=COLORS[k][0];q.border='2px solid '+COLORS[k][1];q.borderRadius=C.metro?'0':'4px';
    b.addEventListener('click',function(e){e.preventDefault();e.stopPropagation();pHide();H.add(k);});
    d.appendChild(b);
  });
  return d;
}
function pShow(){
  try{
    if(!H.palette||H.key==null||(!H.cont&&!supported()))return pHide();
    var ae=document.activeElement;
    if(ae&&(ae.isContentEditable||/^(INPUT|TEXTAREA|SELECT)$/.test(ae.tagName||'')))return pHide();
    if(H.list.length>=MAXN)return pHide();
    var r=selRange();
    if(!r||r.collapsed)return pHide();
    var rs=r.getClientRects();
    if(!rs.length)return pHide();
    var q=rs[rs.length-1];
    if(!P.el)P.el=pBuild();
    var el=P.el;
    document.documentElement.appendChild(el);   // 毎回いちばん後ろに付け直して、ほかの表示より手前に出す
    el.style.display='block';
    var w=el.offsetWidth,h=el.offsetHeight,vw=window.innerWidth,vh=window.innerHeight;
    var left=Math.min(Math.max(4,q.right-w),Math.max(4,vw-w-4));
    var top=q.bottom+6;
    if(top+h>vh-4)top=Math.max(4,rs[0].top-h-6);
    el.style.left=left+'px';el.style.top=top+'px';
  }catch(e){pHide();}
}
document.addEventListener('mouseup',function(e){
  if(e.button!==0||!H.palette||(P.el&&e.target&&P.el.contains(e.target)))return;   // 左ボタンだけ（右クリックのメニューと重ならないように）
  clearTimeout(P.t);P.t=setTimeout(pShow,15);
},true);
document.addEventListener('mousedown',function(e){if(P.el&&!(e.target&&P.el.contains(e.target)))pHide();},true);
document.addEventListener('keydown',function(){if(P.el&&P.el.style.display!=='none')pHide();},true);
document.addEventListener('selectionchange',function(){if(P.el&&P.el.style.display!=='none'&&!selRange())pHide();});
window.addEventListener('scroll',function(){if(P.el&&P.el.style.display!=='none')pHide();},true);
window.addEventListener('resize',pHide);

// Alt+H：選んだ範囲がすでに全部ハイライトなら、その範囲のハイライトを解除する。そうでなければ引く（color が null なら最後に使った色）。
// 文字を選ばず、ハイライトの上をクリックしてカーソルを置いただけのときは、そのハイライト1か所を解除する。
// 戻り値：ok（引いた）/ del（解除した）/ none / long / max / err
function trimR(flat,s,e){
  var t=flat.text;
  while(s<e&&isWs(t.charCodeAt(s)))s++;
  while(e>s&&isWs(t.charCodeAt(e-1)))e--;
  return[s,e];
}
function onlyWs(flat,a,b){for(var i=a;i<b;i++)if(!isWs(flat.text.charCodeAt(i)))return false;return true;}
// [s,e) が、いまのハイライトだけで隙間なく（空白を除いて）覆われているか
function covered(flat,s,e){
  var xs=H.list.filter(function(o){return o.ok&&o.e>s&&o.s<e;}).sort(function(a,b){return a.s-b.s;});
  if(!xs.length)return false;
  var pos=s;
  for(var i=0;i<xs.length;i++){
    var o=xs[i];
    if(o.s>pos){if(!onlyWs(flat,pos,Math.min(o.s,e)))return false;}
    if(o.e>pos)pos=o.e;
    if(pos>=e)return true;
  }
  return pos>=e||onlyWs(flat,pos,e);
}
// [s,e) の部分のハイライトだけを外す（はみ出した部分は残す）
function unmark(flat,s,e){
  var out=[],pieces=[];
  H.list.forEach(function(o){
    if(!o.ok||o.e<=s||o.s>=e){out.push(o);return;}
    var reuse=o.id;
    if(o.s<s){var p1=mk(flat,o.s,s,o.color,reuse,o.created);if(p1){pieces.push(p1);reuse=newId();}}
    if(o.e>e){var p2=mk(flat,e,o.e,o.color,reuse,o.created);if(p2)pieces.push(p2);}
  });
  H.list=out.concat(pieces);
  paintAll(flat);save();
}
H.toggle=function(color,fb){
  try{
    if(H.key==null)return 'err';
    var cont=container();if(!cont)return 'none';
    var r=selRange();
    if(r){
      var flat=collect(cont,!H.cont);layout(flat);
      var s=offOf(flat,r.startContainer,r.startOffset),e=offOf(flat,r.endContainer,r.endOffset);
      if(s>=0&&e>s){
        var t=trimR(flat,s,e);
        if(t[1]>t[0]&&covered(flat,t[0],t[1])){unmark(flat,t[0],t[1]);clearSelection();return 'del';}
      }
      return H.add(color,fb);
    }
    // 文字を選んでいない：カーソル（クリックした位置）がハイライトの中にあれば、そのハイライトを解除する
    var sel=selObj();
    if(sel&&sel.rangeCount>0&&sel.isCollapsed){
      var cr=sel.getRangeAt(0);
      if(cont.contains(cr.startContainer)){
        var f2=collect(cont,!H.cont);layout(f2);
        var off=offOf(f2,cr.startContainer,cr.startOffset);
        if(off>=0){
          for(var i=H.list.length-1;i>=0;i--){
            var o=H.list[i];
            if(o.ok&&o.s<=off&&off<=o.e){unmark(f2,o.s,o.e);return 'del';}
          }
        }
      }
    }
    return H.add(color,fb);   // 選択もハイライト上のカーソルも無ければ、これまでどおり（選択が無ければ none）
  }catch(e){return 'err';}
};

// Alt+H：ページにフォーカスがあるときは、WebView2 がキーを握って WPF 側に届かないことがあるので、ページ側で受けて C# へ知らせる
document.addEventListener('keydown',function(e){
  if(e.altKey&&!e.ctrlKey&&!e.shiftKey&&!e.metaKey&&e.code==='KeyH'&&!e.repeat){
    var ae=document.activeElement;
    if(ae&&(ae.isContentEditable||/^(INPUT|TEXTAREA|SELECT)$/.test(ae.tagName||'')))return;
    e.preventDefault();e.stopPropagation();post({t:'hlKey'});
  }
},true);

// 右クリックした位置のハイライト（無ければ null）
H.ctx=function(){
  var id=Date.now()-H.hitT<8000?H.hit:null,color=null;
  if(id)for(var i=0;i<H.list.length;i++)if(H.list[i].id===id){color=H.list[i].color;break;}
  return id&&color?{hit:id,color:color}:null;
};

// color（色を変える）/ del（削除）/ delAll（このページのすべて）
H.cmd=function(id,c,v){
  if(c==='delAll'){H.list=[];clearPaint();save();return;}
  var i=-1;for(var k=0;k<H.list.length;k++)if(H.list[k].id===id){i=k;break;}
  if(i<0)return;
  if(c==='del')H.list.splice(i,1);
  else if(c==='color'){if(!COLORS[v])return;H.list[i].color=v;H.lastColor=v;post({t:'hlColor',color:v});}
  else return;
  var cont=container();if(!cont)return;
  var flat=collect(cont,!H.cont);
  layout(flat);paintAll(flat);save();
};

// リーダーモードの本文に切り替える（content が null ならふつうのページに戻す）
H.reader=function(content,root){
  if(content){
    H.cont=content;H.rroot=root||null;unwatch();
    if(!content._ncHl){
      content._ncHl=1;
      content.addEventListener('contextmenu',function(e){
        var m=e.target&&e.target.closest?e.target.closest('mark[data-nc-hl]'):null;
        H.hitT=Date.now();H.hit=m?m.getAttribute('data-nc-hl'):null;
      },true);
    }
  }else{H.cont=null;H.rroot=null;}
  refresh();
};
})();
""";
}
