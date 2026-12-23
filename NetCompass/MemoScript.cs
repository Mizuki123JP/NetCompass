using System.Text.Json;

namespace NetCompass;

/// <summary>
/// 「ページに貼るメモ」のページ側スクリプト。
///  ・メモは文書の上に position:absolute で置くので、スクロールするとページと一緒に流れる
///  ・ページの CSS の影響を受けないよう、Shadow DOM の中に描く
///  ・変更があるたびに、そのページのメモ一覧を C# 側へ送って保存する（t:'memoSave'）
///  ・メモの右クリックは C# 側へ通知して、NetCompass のメニューを出す（t:'memoMenu'）
/// </summary>
public static class MemoScript
{
    /// <summary>メモの仕組みをページに入れて、key のページのメモを表示する（入れてあれば表示だけ更新）</summary>
    public static string Apply(string key, IReadOnlyList<MemoData> memos)
    {
        var colors = MemoStore.Colors.ToDictionary(c => c.Key, c => new[] { c.Back, c.Edge });
        return "window.__ncMemoCfg=" + JsonSerializer.Serialize(new { colors, css = ThemeManager.IsMetro ? Css + "\n.m{font-family:'Segoe UI','Yu Gothic UI',sans-serif}" : Css }) + ";"
            + Js
            + "window.__ncMemo&&window.__ncMemo.load(" + JsonSerializer.Serialize(key) + "," + JsonSerializer.Serialize(memos) + ");";
    }

    /// <summary>メモを1枚追加する。center=false なら右クリックした位置、true なら表示中の範囲の中ほど</summary>
    public static string Add(bool center) => "window.__ncMemo&&window.__ncMemo.add(" + (center ? "true" : "false") + ");";

    /// <summary>メモを1枚、表示中の範囲の (x, y)（CSS ピクセル）に追加する。Alt+M でマウスの位置に貼るときに使う</summary>
    public static string AddAt(double x, double y)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        return "window.__ncMemo&&window.__ncMemo.add(false," + x.ToString("0.##", ci) + "," + y.ToString("0.##", ci) + ");";
    }

    /// <summary>メモの操作（edit / color / font / collapse / front / dup / del / delAll）</summary>
    public static string Command(string? id, string name, string? value = null) =>
        "window.__ncMemo&&window.__ncMemo.cmd(" + JsonSerializer.Serialize(id) + "," + JsonSerializer.Serialize(name) + ","
        + JsonSerializer.Serialize(value) + ");";

    private const string Css = """
:host{all:initial}
.layer{position:absolute;left:0;top:0;width:0;height:0}
.m{position:absolute;box-sizing:border-box;display:flex;flex-direction:column;border:1px solid var(--e);background:var(--b);color:#2A2A2A;font-family:Meiryo,"Yu Gothic UI","Segoe UI",sans-serif;font-size:14px;text-align:left;direction:ltr}
.m.ed{outline:2px solid #3A6FD8;outline-offset:0}
.m.drag{opacity:.85}
.h{flex:none;height:16px;line-height:16px;padding:0 6px;background:var(--e);color:rgba(0,0,0,.62);font-size:11px;cursor:move;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;user-select:none}
.t{flex:1;min-height:0;width:100%;box-sizing:border-box;margin:0;border:0;padding:6px 8px;background:transparent;color:inherit;font-family:inherit;line-height:1.5;resize:none;outline:none;overflow:auto;white-space:pre-wrap;word-break:break-word;cursor:default}
.t::placeholder{color:rgba(0,0,0,.38)}
.m.ed .t{cursor:text}
.g{position:absolute;right:1px;bottom:1px;width:10px;height:10px;box-sizing:border-box;border-right:2px solid var(--e);border-bottom:2px solid var(--e);cursor:nwse-resize}
.m.c{height:auto!important}
.m.c .t,.m.c .g{display:none}
.m.c .h{height:26px;line-height:26px;font-size:12px;color:#2A2A2A;background:var(--b);cursor:pointer;border-left:4px solid var(--e)}
""";

    private const string Js = """
(function(){
if(window.__ncMemo||!document.documentElement)return;
var C=window.__ncMemoCfg||{colors:{},css:''};
var FONTS=[12,14,18];
var M=window.__ncMemo={key:null,hover:null,list:[],els:{},editing:null,timer:0,cx:-1,cy:-1,ct:0,lastColor:'yellow',lastFont:14};
function post(o){try{o.src=location.href;window.__ncPost(JSON.stringify(o));}catch(_){}}
function newId(){return Date.now().toString(36)+Math.random().toString(36).slice(2,8);}

var host=document.createElement('div');
host.setAttribute('data-netcompass-memo','');
host.style.cssText='all:initial;display:block;position:absolute;left:0;top:0;width:0;height:0;overflow:visible;z-index:2147483600;';
var sh=host.attachShadow({mode:'closed'});
var st=document.createElement('style');st.textContent=C.css;sh.appendChild(st);
var layer=document.createElement('div');layer.className='layer';sh.appendChild(layer);
document.documentElement.appendChild(host);
function attach(){if(!host.isConnected&&document.documentElement)document.documentElement.appendChild(host);}
var attachT=0;
function attachLoop(){if(!M.list.length){clearInterval(attachT);attachT=0;return;}attach();}
function kick(){if(!attachT&&M.list.length)attachT=setInterval(attachLoop,2000);}   // メモがあるあいだだけ回す（無ければ止める）

// ページ側のショートカットやクリック処理にメモの操作が渡らないようにする
['pointerdown','pointerup','mousedown','mouseup','click','dblclick','keydown','keyup','keypress','input','beforeinput','paste','copy','cut','touchstart','touchend','selectstart','dragstart']
.forEach(function(t){layer.addEventListener(t,function(e){e.stopPropagation();});});

// 右クリックした位置（メニューの「ここにメモを追加」で使う）
window.addEventListener('contextmenu',function(e){M.cx=e.pageX;M.cy=e.pageY;M.ct=Date.now();},true);
// Delete キー：マウスを乗せているメモを削除（入力中のメモは、中身が空のときだけ削除）
window.addEventListener('keydown',function(e){
if(e.key!=='Delete'||e.ctrlKey||e.altKey||e.shiftKey||e.metaKey||e.isComposing)return;
if(M.editing)return;
var m=M.hover;if(!m||M.list.indexOf(m)<0)return;
var a=document.activeElement;
if(a&&a!==host&&(a.isContentEditable||/^(INPUT|TEXTAREA|SELECT)$/.test(a.tagName)))return;
e.preventDefault();e.stopPropagation();del(m);
},true);
window.addEventListener('pagehide',function(){if(M.timer)flush();});
document.addEventListener('visibilitychange',function(){if(document.visibilityState==='hidden'&&M.timer)flush();});

function snapshot(){return M.list.map(function(m){return{id:m.id,x:m.x,y:m.y,w:m.w,h:m.h,text:m.text,color:m.color,font:m.font,collapsed:!!m.collapsed,updated:m.updated||0};});}
function flush(){clearTimeout(M.timer);M.timer=0;if(M.key!=null)post({t:'memoSave',key:M.key,memos:snapshot()});}
function save(d){clearTimeout(M.timer);if(d>0)M.timer=setTimeout(flush,d);else flush();}

function fmt(t){var d=new Date(t||Date.now());function p(n){return(n<10?'0':'')+n;}return d.getFullYear()+'/'+(d.getMonth()+1)+'/'+d.getDate()+' '+p(d.getHours())+':'+p(d.getMinutes());}
function head(m){
var el=M.els[m.id];if(!el)return;
if(m.collapsed){
var line='';var ls=(m.text||'').split('\n');for(var i=0;i<ls.length;i++){if(ls[i].trim()){line=ls[i].trim();break;}}
el._h.textContent=line||'（空のメモ）';el._h.title='クリックで開く / ドラッグで移動';
}else{el._h.textContent=fmt(m.updated);el._h.title='ドラッグで移動';}
}
function paint(m){
var el=M.els[m.id];if(!el)return;
var c=C.colors[m.color]||C.colors.yellow||['#FFF4B0','#E2C95A'];
el.style.setProperty('--b',c[0]);el.style.setProperty('--e',c[1]);
el.style.left=m.x+'px';el.style.top=m.y+'px';el.style.width=m.w+'px';el.style.height=m.h+'px';
el.classList.toggle('c',!!m.collapsed);
el._t.style.fontSize=m.font+'px';
if(el._t.value!==m.text)el._t.value=m.text;
head(m);
}
function del(m){if(M.editing===m)M.editing=null;if(M.hover===m)M.hover=null;var el=M.els[m.id];if(el)el.remove();delete M.els[m.id];var i=M.list.indexOf(m);if(i>=0)M.list.splice(i,1);z();save(0);}
function z(){M.list.forEach(function(m,i){var el=M.els[m.id];if(el)el.style.zIndex=String(i+1);});}
function front(m){var i=M.list.indexOf(m);if(i>=0&&i<M.list.length-1){M.list.splice(i,1);M.list.push(m);z();save(0);}}

function edit(m,toEnd){
var el=M.els[m.id];if(!el)return;
if(M.editing&&M.editing!==m){var o=M.els[M.editing.id];if(o)o._t.blur();}
if(m.collapsed){m.collapsed=false;paint(m);save(0);}
front(m);
M.editing=m;el.classList.add('ed');
var t=el._t;t.readOnly=false;
if(toEnd){t.focus();var n=t.value.length;try{t.setSelectionRange(n,n);}catch(e){}}
}
function endEdit(m){
if(M.editing!==m)return;
M.editing=null;
var el=M.els[m.id];if(el){el.classList.remove('ed');el._t.readOnly=true;}
head(m);save(0);
}

function drag(e,m,el,mode){
front(m);
if(M.editing&&M.editing!==m){var o=M.els[M.editing.id];if(o)o._t.blur();}
var tg=e.currentTarget,sx=e.clientX,sy=e.clientY,ox=m.x,oy=m.y,ow=m.w,oh=m.h,moved=false;
try{tg.setPointerCapture(e.pointerId);}catch(_){}
function mv(ev){
var dx=ev.clientX-sx,dy=ev.clientY-sy;
if(!moved&&Math.abs(dx)+Math.abs(dy)<4)return;
if(!moved){moved=true;el.classList.add('drag');}
if(mode==='move'){m.x=Math.max(0,Math.round(ox+dx));m.y=Math.max(0,Math.round(oy+dy));el.style.left=m.x+'px';el.style.top=m.y+'px';}
else{m.w=Math.max(120,Math.min(1600,Math.round(ow+dx)));m.h=Math.max(60,Math.min(1600,Math.round(oh+dy)));el.style.width=m.w+'px';el.style.height=m.h+'px';}
}
function up(){
tg.removeEventListener('pointermove',mv);tg.removeEventListener('pointerup',up);tg.removeEventListener('pointercancel',up);
el.classList.remove('drag');
if(moved)save(0);else if(mode==='move')edit(m,true);
}
tg.addEventListener('pointermove',mv);tg.addEventListener('pointerup',up);tg.addEventListener('pointercancel',up);
}

function build(m){
var el=document.createElement('div');el.className='m';
var h=document.createElement('div');h.className='h';
var t=document.createElement('textarea');t.className='t';t.readOnly=true;t.spellcheck=false;t.placeholder='クリックして入力';
t.setAttribute('aria-label','メモ');
var g=document.createElement('div');g.className='g';g.title='ドラッグで大きさを変更';
el.appendChild(h);el.appendChild(t);el.appendChild(g);
el._h=h;el._t=t;M.els[m.id]=el;layer.appendChild(el);
h.addEventListener('mousedown',function(e){e.preventDefault();});
g.addEventListener('mousedown',function(e){e.preventDefault();});
h.addEventListener('pointerdown',function(e){if(e.button===0)drag(e,m,el,'move');});
g.addEventListener('pointerdown',function(e){if(e.button===0)drag(e,m,el,'size');});
t.addEventListener('pointerdown',function(e){if(e.button===0&&t.readOnly)edit(m,false);});
t.addEventListener('input',function(){m.text=t.value;m.updated=Date.now();save(500);});
t.addEventListener('blur',function(){endEdit(m);});
t.addEventListener('keydown',function(e){if(e.key==='Escape'){e.preventDefault();t.blur();}
else if(e.key==='Delete'&&!e.ctrlKey&&!e.altKey&&!e.shiftKey&&!e.isComposing&&t.value===''){e.preventDefault();del(m);}});
el.addEventListener('pointerenter',function(){M.hover=m;});
el.addEventListener('pointerleave',function(){if(M.hover===m)M.hover=null;});
el.addEventListener('contextmenu',function(e){
e.preventDefault();e.stopPropagation();
post({t:'memoMenu',key:M.key,id:m.id,color:m.color,font:m.font,collapsed:!!m.collapsed});
});
return el;
}
function norm(o){
return{id:String(o.id||newId()),x:+o.x||0,y:+o.y||0,w:+o.w||220,h:+o.h||160,text:String(o.text||''),
color:C.colors[o.color]?o.color:'yellow',font:FONTS.indexOf(+o.font)>=0?+o.font:14,collapsed:!!o.collapsed,updated:+o.updated||0};
}

M.load=function(key,list){
attach();
if(key===M.key)return;
if(M.timer)flush();
M.key=key;M.editing=null;M.els={};layer.textContent='';
M.list=(list||[]).map(norm);kick();
M.list.forEach(function(m){build(m);paint(m);});
z();
};

M.add=function(center,px,py){
if(M.key==null||M.list.length>=100)return false;
var de=document.documentElement,w=220,h=160,x,y;
if(typeof px==='number'&&typeof py==='number'){x=window.scrollX+Math.min(px,Math.max(0,window.innerWidth-w-4));y=window.scrollY+Math.min(py,Math.max(0,window.innerHeight-h-4));}
else if(!center&&M.cx>=0&&Date.now()-M.ct<30000){x=M.cx;y=M.cy;}
else{x=window.scrollX+Math.max(0,(window.innerWidth-w)/2);y=window.scrollY+Math.max(0,window.innerHeight/3-h/2);}
var maxX=Math.max(0,Math.max(de.scrollWidth,window.innerWidth)-w-4);
x=Math.min(Math.max(0,x),maxX);y=Math.max(0,y);
var m={id:newId(),x:Math.round(x),y:Math.round(y),w:w,h:h,text:'',color:M.lastColor,font:M.lastFont,collapsed:false,updated:Date.now()};
M.list.push(m);build(m);paint(m);z();save(0);kick();
edit(m,true);
return true;
};

M.cmd=function(id,c,v){
if(c==='delAll'){M.editing=null;M.list=[];M.els={};layer.textContent='';save(0);return;}
var m=null;for(var i=0;i<M.list.length;i++)if(M.list[i].id===id){m=M.list[i];break;}
if(!m)return;
var el=M.els[m.id];
if(c==='edit')edit(m,true);
else if(c==='color'){if(C.colors[v]){m.color=v;M.lastColor=v;paint(m);save(0);}}
else if(c==='font'){v=+v;if(FONTS.indexOf(v)>=0){m.font=v;M.lastFont=v;paint(m);save(0);}}
else if(c==='collapse'){if(M.editing===m&&el)el._t.blur();m.collapsed=!m.collapsed;paint(m);save(0);}
else if(c==='front')front(m);
else if(c==='dup'){if(M.list.length>=100)return;var n=norm(m);n.id=newId();n.x=m.x+24;n.y=m.y+24;n.updated=Date.now();M.list.push(n);build(n);paint(n);z();save(0);kick();}
else if(c==='del')del(m);
};
})();
""";
}
