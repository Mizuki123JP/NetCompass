namespace NetCompass;

/// <summary>
/// ページ全体翻訳のためのスクリプト。JavaScript がやるのは「翻訳する文の取り出し」「結果の書き戻し」「元に戻す」だけ（通信はしない）。
/// 触るのは本文の文字（テキストノード）だけなので、DOM の構造やレイアウトはそのまま。
/// 入力欄・編集できる要素・非表示の要素・script/style/noscript などの文字は、取り出さない。
/// </summary>
public static class TranslatePageScript
{
    /// <summary>1ページで取り出す文字数・文の数の上限（長いページは先頭の部分だけ）</summary>
    public const int MaxChars = 30000;
    public const int MaxNodes = 1000;

    /// <summary>翻訳する文を取り出す。返り値: { already, truncated, items:[[番号,文],...] }（元の文字はページ内に控えておく）</summary>
    public static string Collect => CollectJs.Replace("@MAXCHARS@", MaxChars.ToString()).Replace("@MAXNODES@", MaxNodes.ToString());

    /// <summary>翻訳結果 [[番号,文],...] を書き戻す。返り値は書き戻した数</summary>
    public static string Apply(IEnumerable<KeyValuePair<int, string>> pairs) =>
        ApplyJs + System.Text.Json.JsonSerializer.Serialize(pairs.Select(p => new object[] { p.Key, p.Value })) + ");";

    /// <summary>元の文字に戻す。返り値は戻した数</summary>
    public const string Restore = """
(function(){
var T=window.__ncTr,n=0;
if(!T)return 0;
for(var i=0;i<T.nodes.length;i++){var nd=T.nodes[i];if(T.applied[i]!==undefined&&nd&&nd.isConnected&&nd.nodeValue===T.applied[i]){nd.nodeValue=T.orig[i];n++;}}
window.__ncTr=null;
return n;
})()
""";

    private const string ApplyJs = """
(function(p){
var T=window.__ncTr,n=0;
if(!T)return 0;
for(var k=0;k<p.length;k++){
  var i=p[k][0],t=p[k][1],nd=T.nodes[i];
  if(typeof t!=='string'||t.length===0||!nd||!nd.isConnected||nd.nodeValue!==T.orig[i])continue;   // 取り出したあとにページが書き換えた文字は触らない
  var v=T.lead[i]+t+T.trail[i];
  nd.nodeValue=v;T.applied[i]=v;n++;
}
T.on=n>0;
return n;
})(
""";

    private const string CollectJs = """
(function(){
var T=window.__ncTr;
if(T&&T.on)return {already:true,truncated:false,items:[]};
var MAXC=@MAXCHARS@,MAXN=@MAXNODES@;
var skip={SCRIPT:1,STYLE:1,NOSCRIPT:1,TEMPLATE:1,TEXTAREA:1,INPUT:1,SELECT:1,OPTION:1,OPTGROUP:1,DATALIST:1,CODE:1,PRE:1,KBD:1,SAMP:1,SVG:1,MATH:1,CANVAS:1,IFRAME:1,FRAME:1,OBJECT:1,EMBED:1,VIDEO:1,AUDIO:1,HEAD:1,TITLE:1};
function rejectEl(el){
  if(skip[el.tagName.toUpperCase()])return true;
  if(el.isContentEditable||el.hasAttribute('contenteditable'))return true;
  var tr=el.getAttribute('translate');if(tr&&tr.toLowerCase()==='no')return true;
  if(el.classList&&el.classList.contains('notranslate'))return true;
  if(el.hidden||(el.id&&el.id.indexOf('__nc')===0))return true;   // NetCompass 自身が差し込んだもの（メモなど）
  for(var a=0;a<el.attributes.length;a++){if(el.attributes[a].name.indexOf('data-nc')===0)return true;}
  try{var c=getComputedStyle(el);if(c.display==='none'||c.visibility==='hidden')return true;}catch(x){}
  return false;
}
var items=[],nodes=[],orig=[],lead=[],trail=[],total=0,truncated=false;
var root=document.body;
if(!root)return {already:false,truncated:false,items:[]};
var w=document.createTreeWalker(root,NodeFilter.SHOW_ELEMENT|NodeFilter.SHOW_TEXT,{acceptNode:function(n){
  if(n.nodeType===1)return rejectEl(n)?NodeFilter.FILTER_REJECT:NodeFilter.FILTER_SKIP;
  return NodeFilter.FILTER_ACCEPT;
}});
var nd;
while((nd=w.nextNode())){
  var v=nd.nodeValue;if(!v)continue;
  var m=/^(\s*)([\s\S]*?)(\s*)$/.exec(v);var core=m[2];
  if(core.length===0||!/[A-Za-z\u00C0-\u024F\u0370-\u1FFF\u3040-\u30FF\u3400-\u9FFF\uAC00-\uD7AF]/.test(core))continue;   // 記号・数字だけの文字は翻訳しない
  if(core.length>5000)continue;
  if(items.length>=MAXN||total+core.length>MAXC){truncated=true;break;}
  nodes.push(nd);orig.push(v);lead.push(m[1]);trail.push(m[3]);
  items.push([nodes.length-1,core]);total+=core.length;
}
window.__ncTr={nodes:nodes,orig:orig,lead:lead,trail:trail,applied:[],on:false};
return {already:false,truncated:truncated,items:items};
})()
""";
}
