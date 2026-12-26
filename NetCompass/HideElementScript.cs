namespace NetCompass;

/// <summary>「選択して要素を非表示」用のスクリプト。もう一度実行するとモードを終了する</summary>
public static class HideElementScript
{
    /// <summary>保存済みの非表示ルールをページに適用する（rules が空なら適用を解除する）</summary>
    public static string Apply(IReadOnlyList<string> rules) =>
        "(function(r){var s=document.getElementById('__ncHideCss');if(!r.length){if(s)s.remove();return;}"
        + "var e=document.documentElement;if(!e)return;if(!s){s=document.createElement('style');s.id='__ncHideCss';e.appendChild(s);}"
        + "s.textContent=r.map(function(x){return x+'{display:none!important}';}).join('\\n');})("
        + System.Text.Json.JsonSerializer.Serialize(rules) + ");";

    /// <summary>モード開始。save が true のときは、隠した要素を C# 側に通知して保存する</summary>
    public static string Start(bool save) => "window.__ncHideSave=" + (save ? "true" : "false") + ";window.__ncHideAccent="
        + System.Text.Json.JsonSerializer.Serialize(ThemeManager.CurrentAccent is { } a ? "#" + a : "") + ";" + Js;

    private const string Js = """
(function(){
var H=window.__ncHide;
if(H){H.stop();return;}
H=window.__ncHide={stack:[]};
var save=window.__ncHideSave===true;
function post(o){try{o.src=location.href;window.__ncPost(JSON.stringify(o));}catch(e){}}
var box=document.createElement('div');
box.style.cssText='position:fixed;z-index:2147483646;pointer-events:none;background:rgba(255,80,80,.25);outline:2px solid #D00;display:none;';
var bar=document.createElement('div');
bar.style.cssText='position:fixed;z-index:2147483647;left:50%;top:8px;transform:translateX(-50%);background:#ECE9D8;color:#000;border:2px outset #fff;padding:4px 12px;font:12px sans-serif;pointer-events:none;';
var accent=window.__ncHideAccent;
if(accent){   // MetroUI テーマ：上端いっぱいのアクセント色の帯。選択中の枠も同じ色
bar.style.cssText='all:initial;position:fixed;z-index:2147483647;left:0;right:0;top:0;background:'+accent+';color:#fff;padding:10px 16px;font:14px "Segoe UI","Yu Gothic UI",sans-serif;text-align:center;pointer-events:none;';
box.style.outline='2px solid '+accent;box.style.background=accent+'40';
}
bar.textContent='選択して要素を非表示'+(save?'（このサイトで保存）':'')+'： クリックで非表示 / Ctrl+Z で元に戻す / Esc で終了';
var root=document.documentElement;
root.appendChild(box);root.appendChild(bar);
function ok(el){return el&&el!==box&&el!==bar&&el!==document.body&&el!==root;}
function pick(e){var el=document.elementFromPoint(e.clientX,e.clientY);return ok(el)?el:null;}
function sel(el){
var o=el,p=[];
while(el&&el.nodeType===1&&el!==root){
if(el.id){var q='#'+CSS.escape(el.id);if(document.querySelectorAll(q).length===1){p.unshift(q);break;}}
var i=1;
for(var c=el.previousElementSibling;c;c=c.previousElementSibling)if(c.tagName===el.tagName)i++;
p.unshift(el.tagName.toLowerCase()+':nth-of-type('+i+')');
el=el.parentElement;
}
var s=p.join('>');
try{return document.querySelector(s)===o?s:'';}catch(e){return '';}
}
function move(e){
if(!e.isTrusted)return;
var cur=pick(e);
if(!cur){box.style.display='none';return;}
var r=cur.getBoundingClientRect(),b=box.style;
b.display='block';b.left=r.left+'px';b.top=r.top+'px';b.width=r.width+'px';b.height=r.height+'px';
}
function block(e){e.preventDefault();e.stopPropagation();e.stopImmediatePropagation();}
function click(e){
if(!e.isTrusted){block(e);return;}
block(e);
var el=pick(e);
if(!el)return;
var s=sel(el);
H.stack.push({el:el,s:s,d:el.style.getPropertyValue('display'),p:el.style.getPropertyPriority('display')});
el.style.setProperty('display','none','important');
box.style.display='none';
if(save&&s)post({t:'hide',sel:s});
}
function key(e){
if(!e.isTrusted)return;
if(e.key==='Escape'){e.preventDefault();H.stop();}
else if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='z'){
e.preventDefault();var u=H.stack.pop();
if(u){
if(u.d)u.el.style.setProperty('display',u.d,u.p);else u.el.style.removeProperty('display');
if(save&&u.s)post({t:'unhide',sel:u.s});
}
}
}
var ev=['mousedown','mouseup','pointerdown','pointerup','auxclick','dblclick','contextmenu'];
ev.forEach(function(t){document.addEventListener(t,block,true);});
document.addEventListener('mousemove',move,true);
document.addEventListener('click',click,true);
document.addEventListener('keydown',key,true);
H.stop=function(){
ev.forEach(function(t){document.removeEventListener(t,block,true);});
document.removeEventListener('mousemove',move,true);
document.removeEventListener('click',click,true);
document.removeEventListener('keydown',key,true);
box.remove();bar.remove();window.__ncHide=null;
post({t:'end'});
};
})();
""";
}
