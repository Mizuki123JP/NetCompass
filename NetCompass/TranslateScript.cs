namespace NetCompass;

/// <summary>
/// 翻訳の前にページの中を調べるスクリプト（読み取り専用。ページは書き換えない・何も送信しない）。
/// 返すのは「入力フォームがあるか」「選択範囲が入力欄にかかっていないか」「選択した文字」「見えているフレームのURL」だけ。
/// 入力欄の値（value）は一切読まない。
/// </summary>
public static class TranslateScript
{
    public const string Probe = """
(function(){
var r={form:false,selBlocked:false,text:'',frames:[],translated:false};
try{
var d=document,i,e;
r.translated=!!(window.__ncTr&&window.__ncTr.on);
function vis(el){try{var b=el.getBoundingClientRect();if(!(b.width>0&&b.height>0))return false;var c=getComputedStyle(el);return c.visibility!=='hidden'&&c.display!=='none';}catch(x){return false;}}
function anyVisible(sel){var l=d.querySelectorAll(sel);for(var k=0;k<l.length&&k<200;k++){if(vis(l[k]))return true;}return false;}
// 1) ログイン・決済・個人情報のフォーム（見えている入力欄だけを数える）
if(anyVisible('input[type="password"],input[autocomplete="current-password"],input[autocomplete="new-password"],input[autocomplete="one-time-code"],input[autocomplete^="cc-"]')){r.form=true;}
else{
  var card=/(card.?(number|no|num)|cc.?(num|number)|cvv|cvc|security.?code|card.?holder|expir)/i;
  var pers=/^(name|given-name|family-name|additional-name|email|tel|street-address|address-line1|address-line2|postal-code|bday|username)$/;
  var ins=d.querySelectorAll('input:not([type=hidden]):not([type=checkbox]):not([type=radio]):not([type=submit]):not([type=button]):not([type=image])');
  var n=0;
  for(i=0;i<ins.length&&i<400;i++){
    e=ins[i];if(!vis(e))continue;
    var ac=(e.getAttribute('autocomplete')||'').toLowerCase().split(/\s+/).pop();
    if(card.test((e.name||'')+' '+(e.id||'')+' '+ac)){r.form=true;break;}
    if(pers.test(ac))n++;
  }
  if(n>=3)r.form=true;
}
// 2) 見えているフレーム（中身は見えないので、URLを C# 側で判定する）
var fr=d.querySelectorAll('iframe,frame');
for(i=0;i<fr.length&&r.frames.length<30;i++){if(vis(fr[i])&&fr[i].src)r.frames.push(String(fr[i].src).slice(0,300));}
// 3) 選択範囲。入力欄・編集できる要素にかかっていたら使わない
var s=window.getSelection();
if(s&&s.rangeCount>0&&!s.isCollapsed){
  var bad=false,rg=s.getRangeAt(0),ae=d.activeElement;
  if(ae&&(/^(INPUT|TEXTAREA|SELECT)$/.test(ae.tagName)||ae.isContentEditable))bad=true;
  function editable(nd){while(nd){if(nd.nodeType===1){if(/^(INPUT|TEXTAREA|SELECT|OPTION)$/.test(nd.tagName)||nd.isContentEditable)return true;}nd=nd.parentNode||nd.host;}return false;}
  if(editable(s.anchorNode)||editable(s.focusNode)||editable(rg.commonAncestorContainer))bad=true;
  if(!bad){
    var cs=d.querySelectorAll('input,textarea,select,[contenteditable]:not([contenteditable="false"])');
    for(i=0;i<cs.length&&i<2000;i++){try{if(rg.intersectsNode(cs[i])){bad=true;break;}}catch(x){}}
  }
  if(bad)r.selBlocked=true;else r.text=String(s.toString()).slice(0,20000);
}
}catch(x){r.form=true;r.selBlocked=true;r.text='';}   // 調べられなかったときは、安全な側（翻訳しない）に倒す
return r;
})()
""";
}
