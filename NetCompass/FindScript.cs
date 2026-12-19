namespace NetCompass;

/// <summary>ページ内検索用のスクリプト（一致箇所をすべて強調表示し、現在位置を管理する）</summary>
public static class FindScript
{
    public const string Js = """
(function(){
if(window.__ncFind) return;
var F=window.__ncFind={marks:[],idx:-1};
var BASE='background:#FFE066 !important;color:#000 !important;border-radius:0;padding:0;margin:0;';
var CUR='background:#FF9632 !important;outline:2px solid #C25A00;';
function res(){return JSON.stringify({count:F.marks.length,index:F.idx});}
F.clear=function(){
  var ms=document.querySelectorAll('mark[data-nc-find]');
  for(var i=0;i<ms.length;i++){var m=ms[i],p=m.parentNode;if(!p)continue;p.replaceChild(document.createTextNode(m.textContent),m);p.normalize();}
  F.marks=[];F.idx=-1;
};
F.go=function(dir){
  var n=F.marks.length; if(!n) return res();
  if(F.idx>=0&&F.marks[F.idx]) F.marks[F.idx].style.cssText=BASE;
  F.idx=((F.idx+dir)%n+n)%n;
  var c=F.marks[F.idx]; c.style.cssText=BASE+CUR;
  try{c.scrollIntoView({block:'center',inline:'nearest'});}catch(e){}
  return res();
};
F.search=function(q,cs,word,rx){
  F.clear();
  if(!q) return res();
  var src=rx?q:q.replace(/[.*+?^${}()|[\]\\]/g,'\\$&');
  var flags='g'+(cs?'':'i');
  if(word){src='(?<![\\p{L}\\p{N}_])(?:'+src+')(?![\\p{L}\\p{N}_])';flags+='u';}
  var re; try{re=new RegExp(src,flags);}catch(e){return JSON.stringify({count:0,index:-1,error:true});}
  var root=document.body||document.documentElement;
  var walker=document.createTreeWalker(root,NodeFilter.SHOW_TEXT,{acceptNode:function(n){
    var p=n.parentNode; if(!p) return NodeFilter.FILTER_REJECT;
    var t=p.nodeName;
    if(t==='SCRIPT'||t==='STYLE'||t==='NOSCRIPT'||t==='TEXTAREA'||t==='TITLE') return NodeFilter.FILTER_REJECT;
    if(!n.nodeValue||!n.nodeValue.trim()) return NodeFilter.FILTER_REJECT;
    return NodeFilter.FILTER_ACCEPT;}});
  var nodes=[],n; while((n=walker.nextNode())) nodes.push(n);
  var total=0;
  for(var i=0;i<nodes.length&&total<5000;i++){
    var node=nodes[i],text=node.nodeValue,m,last=0,frag=null; re.lastIndex=0;
    while((m=re.exec(text))!==null){
      if(m[0].length===0){re.lastIndex++;continue;}
      if(!frag) frag=document.createDocumentFragment();
      if(m.index>last) frag.appendChild(document.createTextNode(text.substring(last,m.index)));
      var mk=document.createElement('mark'); mk.setAttribute('data-nc-find','1'); mk.style.cssText=BASE; mk.textContent=m[0];
      frag.appendChild(mk); F.marks.push(mk); last=m.index+m[0].length; total++;
      if(total>=5000) break;
    }
    if(frag){ if(last<text.length) frag.appendChild(document.createTextNode(text.substring(last))); node.parentNode.replaceChild(frag,node); }
  }
  return F.go(1);
};
})();

""";
}
