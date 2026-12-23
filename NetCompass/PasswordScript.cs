namespace NetCompass;

/// <summary>
/// ページに差し込むスクリプト。ログイン・登録フォームの送信を見つけて NetCompass に知らせ（保存の確認は NetCompass 側の画面で行う）、
/// 保存済みのログイン情報が返ってきたら入力欄に入れる。最上位のページ（http/https）だけで動く
/// </summary>
internal static class PasswordScript
{
    /// <summary>パスワード欄が見えているか（"true"/"false" が返る）。送信後にログイン画面が残っていれば、失敗とみなして保存しない</summary>
    public const string HasVisiblePassword =
        "(function(){var a=document.querySelectorAll('input[type=password]');for(var i=0;i<a.length;i++){var r=a[i].getBoundingClientRect(),s=getComputedStyle(a[i]);if(r.width>0&&r.height>0&&s.visibility!=='hidden'&&s.display!=='none')return true}return false})()";

    /// <summary>
    /// iframe の中のスクリプトから通知が届かないとき（Apple のログイン欄など）に、NetCompass 側から iframe に実行して、いまの状態を読む。
    /// 結果は JSON の文字列：{p:パスワード欄が見えているか(0/1), u:ユーザー名, w:パスワード}（送信元は本体側が別に読む）
    /// </summary>
    public const string Probe = """
(function(){
var vis=function(el){try{var r=el.getBoundingClientRect(),s=getComputedStyle(el);return r.width>0&&r.height>0&&s.visibility!=='hidden'&&s.display!=='none'}catch(e){return false}};
var pws=Array.prototype.filter.call(document.querySelectorAll('input[type=password]'),vis);
if(!pws.length)return JSON.stringify({p:0});
var wv=pws.filter(function(x){return x.value});
var pw=wv.length?wv[wv.length-1]:pws[0];
var all=(pw.form||document).querySelectorAll('input'),u='';
for(var i=0;i<all.length;i++){var el=all[i];if(el===pw)break;var t=(el.type||'text').toLowerCase();
  if((t==='text'||t==='email'||t==='tel')&&!el.disabled&&el.value)u=String(el.value).trim()}
if(!u){var h=document.querySelector('input[autocomplete=username],input[name=accountName],input[name=identifier],input[name=username],input[name=email],input[type=email]');if(h&&h.value)u=String(h.value).trim()}
return JSON.stringify({p:1,u:u,w:pw.value})})()
""";

    /// <summary>
    /// ページに差し込むスクリプト。nonce は、そのタブ（WebView2）だけの秘密の文字列で、スクリプトの中（クロージャ）にだけ持つ。
    /// ログイン情報の問い合わせ・選択・保存の通知（pwReady / pwPick / pwSubmit）には、これを付けて送る。
    /// 本体側は一致しない通知を無視するので、ページの別のスクリプトが chrome.webview.postMessage を直接呼んでも、
    /// 保存済みのパスワードは取り出せない（取り出せるのは、スクリプト自身が本物のクリックを受けて送った選択だけ）
    /// </summary>
    public static string For(string nonce) => Template.Replace("__NC_NONCE__", nonce);

    private const string Template = """
(function(){
if(window.__ncPw)return;
if(!/^https?:$/.test(location.protocol))return;
var wv=window.chrome&&window.chrome.webview;
if(!wv)return;
window.__ncPw=true;
var pk=window.__ncPasskey;   /* パスキーの要求の預かり（MainWindow の PasskeyHookScript） */
/* 送信用の関数と秘密の文字列は、ここで控えて閉じ込める（あとからページが chrome.webview.postMessage を差し替えても、盗み見られない） */
var NONCE='__NC_NONCE__',pm0=wv.postMessage,apply=Reflect.apply,keys=Object.keys,listen0=EventTarget.prototype.addEventListener;
/* 送る入れ物はプロトタイプなしで作る（ページが Object.prototype に仕込んだ setter や toJSON を通らないように） */
var post=function(o){try{var m={__proto__:null};for(var ks=keys(o),i=0;i<ks.length;i++)m[ks[i]]=o[ks[i]];if(m.t==='pwReady'||m.t==='pwPick'||m.t==='pwSubmit')m.n=NONCE;apply(pm0,wv,[m])}catch(e){}};
/* 後から付けるクリックの処理も、控えた関数で登録する（onclick への代入だと、ページに処理を横取りされる） */
var listen=function(el,type,fn){apply(listen0,el,[type,fn])};
/* パネルを作る・見えているかを調べるのに使う関数も、ページより先に控える（ページに中身を作り替えられないように） */
var make0=document.createElement,add0=Node.prototype.appendChild,attach0=Element.prototype.attachShadow,rect0=Element.prototype.getBoundingClientRect;
var setter=function(proto,name){return Object.getOwnPropertyDescriptor(proto,name).set};
var textSet=setter(Node.prototype,'textContent'),classSet=setter(Element.prototype,'className'),titleSet=setter(HTMLElement.prototype,'title'),typeSet=setter(HTMLButtonElement.prototype,'type');
var make=function(tag,cls){var e=apply(make0,document,[tag]);if(cls)apply(classSet,e,[cls]);return e};
var add=function(p,c){apply(add0,p,[c])},text=function(e,v){apply(textSet,e,[v])};
var exec0=RegExp.prototype.exec,matches=function(re,v){return apply(exec0,re,[v])!==null};
var IO=window.IntersectionObserver,observe0=IO.prototype.observe,unobserve0=IO.prototype.disconnect;
var seenGet=Object.getOwnPropertyDescriptor(IntersectionObserverEntry.prototype,'isVisible');
var rx0=Object.getOwnPropertyDescriptor(DOMRectReadOnly.prototype,'x').get,ry0=Object.getOwnPropertyDescriptor(DOMRectReadOnly.prototype,'y').get;
var raf=window.requestAnimationFrame,perf=window.performance,now0=perf.now;
var now=function(){return apply(now0,perf,[])};
/* クリックジャッキング対策：パネルが透明にされたり、何かを重ねられたりせず、動かされてもいない状態が 0.5 秒続いたあとのクリックだけを受け付ける */
var guard=function(box){
  var since=0,moved=now(),px=null,py=null,on=true;
  var io=new IO(function(es){var v=!!(seenGet&&apply(seenGet.get,es[es.length-1],[]));if(!v)since=0;else if(!since)since=now()},{trackVisibility:true,delay:100,threshold:[0,0.5,1]});
  apply(observe0,io,[box]);
  var watch=function(){if(!on)return;var r=apply(rect0,box,[]),x=apply(rx0,r,[]),y=apply(ry0,r,[]);if(x!==px||y!==py){px=x;py=y;moved=now()}apply(raf,window,[watch])};
  watch();
  return{ok:function(){var r=apply(rect0,box,[]),t=now();return apply(rx0,r,[])===px&&apply(ry0,r,[])===py&&since>0&&t-since>=500&&t-moved>=500},
    stop:function(){on=false;apply(unobserve0,io,[])}}};
post({t:'pwAlive'});
var vis=function(el){try{var r=el.getBoundingClientRect(),s=getComputedStyle(el);return r.width>0&&r.height>0&&s.visibility!=='hidden'&&s.display!=='none'}catch(e){return false}};
var seen=[];
var pws=function(root){
  var q=(root||document).querySelectorAll('input[type=password],input[autocomplete=current-password],input[autocomplete=new-password]');
  var out=Array.prototype.filter.call(q,vis);
  out.forEach(function(el){if(seen.indexOf(el)<0)seen.push(el)});
  return out};
/* 「パスワードを表示する」で type が text に変わった欄も、パスワード欄として扱う */
var shownPws=function(){
  seen=seen.filter(function(el){return el.isConnected});
  return seen.filter(vis)};
var userOf=function(pw){
  var scope=pw.form||document,all=scope.querySelectorAll('input'),best=null;
  for(var i=0;i<all.length;i++){var el=all[i];if(el===pw)break;
    var t=(el.type||'text').toLowerCase();
    if((t==='text'||t==='email'||t==='tel')&&!el.disabled&&vis(el))best=el}
  return best};
var pickPass=function(list){
  var np=list.filter(function(p){return p.autocomplete==='new-password'&&p.value});
  if(np.length)return np[0];
  var v=list.filter(function(p){return p.value});
  if(!v.length)return null;
  if(v.length===1)return v[0];
  if(v.length===2)return v[0].value===v[1].value?v[0]:v[1];
  return v[1]};

/* ── 送信の検知 ── */
/* 最上位のページだけでなく、ログイン欄を iframe に入れているサイトの、その iframe の中でも動く（保存済みの情報は、その iframe 自身のサイトのものだけを受け取る） */
var lastUser='';
document.addEventListener('input',function(e){
  var t=e.target;
  if(!e.isTrusted||!t||t.tagName!=='INPUT')return;
  var ty=(t.type||'text').toLowerCase();
  if(ty==='text'||ty==='email'||ty==='tel')lastUser=String(t.value||'').trim()},true);
var userName=function(pw){
  var u=userOf(pw);
  if(u&&u.value)return String(u.value).trim();
  var h=document.querySelector('input[autocomplete=username],input[name=identifier],input[name=username],input[name=email],input[type=email]');
  if(h&&h.value)return String(h.value).trim();
  return lastUser};
var last=0,lastKey='',diagN=0;
var diag=function(why,list){
  if(diagN++>40)return;
  var ty=[];
  try{ty=Array.prototype.filter.call(document.querySelectorAll('input'),vis).map(function(e){return e.type+':'+(e.value?e.value.length:0)})}catch(e){}
  post({t:'pwDiag',why:why,n:list?list.length:-1,len:list?list.map(function(p){return p.value.length}):[],inputs:ty})};
var capture=function(form){
  var list=pws(form);
  if(!list.length&&form)list=pws();
  if(!list.length)list=shownPws();
  var p=pickPass(list);if(!p){diag('nopass',list);return}
  var o={t:'pwSubmit',user:userName(list[0]),pass:p.value};
  var key=o.user+'\n'+o.pass,now=Date.now();
  if(key===lastKey&&now-last<1000){diag('dup',list);return}
  last=now;lastKey=key;post(o)};
document.addEventListener('submit',function(e){capture(e.target&&e.target.tagName==='FORM'?e.target:null)},true);
document.addEventListener('click',function(e){
  if(!e.isTrusted)return;
  var b=e.target&&e.target.closest&&e.target.closest('button,input[type=submit],input[type=button],[role=button],a');
  if(b){diag('click',pws());capture(b.form||null)}},true);
document.addEventListener('keydown',function(e){
  if(!e.isTrusted||e.key!=='Enter')return;
  var t=e.target;
  if(t&&t.tagName==='INPUT'){diag('enter',pws());capture(t.form||null)}},true);

/* ── 保存済みのログイン情報の選択パネル（パスワード欄の左側に出す。左に空きがなければ、右・下・上の順） ── */
var setVal=function(el,v){
  var d=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value');
  d.set.call(el,v);
  el.dispatchEvent(new Event('input',{bubbles:true}));
  el.dispatchEvent(new Event('change',{bubbles:true}))};
var panel=null,dismissed=new WeakSet(),tick=0;
var removePanel=function(){
  if(panel){panel.guard.stop();panel.host.remove();panel=null}
  clearInterval(tick);tick=0};
var place=function(){
  if(!panel)return;
  var f=panel.field;
  if(!f.isConnected||!vis(f)){removePanel();return}
  var r=f.getBoundingClientRect(),w=panel.host.offsetWidth||268,h=panel.host.offsetHeight||80;
  var vw=window.innerWidth,vh=window.innerHeight,m=8,g=12,left,top;
  if(r.left-w-g>=m){left=r.left-w-g;top=r.top+(r.height-h)/2}
  else if(r.right+w+g<=vw-m){left=r.right+g;top=r.top+(r.height-h)/2}
  else if(r.bottom+g+h<=vh-m){left=Math.max(m,Math.min(r.left,vw-w-m));top=r.bottom+g}
  else{left=Math.max(m,Math.min(r.left,vw-w-m));top=r.top-h-g}
  top=Math.max(m,Math.min(top,vh-h-m));
  panel.host.style.left=left+'px';
  panel.host.style.top=top+'px'};
var col=function(v,d){return typeof v==='string'&&matches(/^#[0-9a-fA-F]{6}$/,v)?v:d};
var fam=function(v){if(typeof v==='string'&&v.indexOf('Segoe UI,')===0)return '"Segoe UI","Yu Gothic UI",sans-serif';var n=typeof v==='string'&&matches(/^[\w \-\u3000-\u9fff]{1,60}$/,v)?v:'Meiryo';return '"'+n+'","Meiryo","Yu Gothic UI",sans-serif'};
var showPanel=function(field,users,th,kind){
  removePanel();
  th=th||{};
  var bg=col(th.bg,'#FFFFFF'),fg=col(th.fg,'#26364F'),line=col(th.line,'#7F8FA9'),hov=col(th.hover,'#DCE8F8'),hovLine=col(th.hoverLine,'#A9C3E8'),
      sub=col(th.sub,'#6B7A94'),band=col(th.band,'#EEF2F8'),bandLine=col(th.bandLine,'#BDC8D9'),ttl=col(th.title,'#2A5090'),xHov=col(th.xHover,'#8EA3C4');
  var host=make('div');
  host.style.cssText='all:initial;position:fixed;left:0;top:0;z-index:2147483647';
  var root=apply(attach0,host,[{mode:'closed'}]);
  var st=make('style');
  /* NetCompass 本体の右クリックメニュー・ダイアログと同じ見た目（直角・フラット・影なし・Meiryo・本体のテーマ色） */
  text(st,'.b{box-sizing:border-box;width:268px;font:12px/1.4 '+fam(th.font)+';background:'+bg+';color:'+fg+';border:1px solid '+line+'}'+
    '.h{display:flex;align-items:center;justify-content:space-between;box-sizing:border-box;min-height:24px;padding:0 2px 0 8px;background:'+band+';border-bottom:1px solid '+bandLine+';color:'+ttl+';font-weight:bold}'+
    '.x{all:unset;box-sizing:border-box;width:22px;height:20px;text-align:center;line-height:18px;cursor:pointer;border:1px solid transparent;color:'+sub+';font-size:14px}'+
    '.x:hover,.x:focus-visible{border-color:'+xHov+';background:'+bg+'}'+
    '.l{max-height:216px;overflow:auto;padding:2px}'+
    '.r{all:unset;box-sizing:border-box;display:flex;align-items:center;gap:8px;width:100%;min-height:24px;padding:0 8px;cursor:pointer;border:1px solid transparent}'+
    '.r:hover,.r:focus-visible{background:'+hov+';border-color:'+hovLine+'}'+
    '.u{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}'+
    '.p{flex:none;color:'+sub+';letter-spacing:1px;font-size:10px}');
  var box=make('div','b'),hd=make('div','h'),ht=make('span'),g=null;
  text(ht,'保存済みのログイン情報');
  var x=make('button','x');apply(typeSet,x,['button']);text(x,'\u00d7');apply(titleSet,x,['閉じる']);
  listen(x,'click',function(e){if(!e.isTrusted)return;dismissed.add(field);removePanel()});
  add(hd,ht);add(hd,x);add(box,hd);
  var l=make('div','l');
  var row=function(name){
    var r=make('button','r');apply(typeSet,r,['button']);
    var u=make('span','u');text(u,name||'(ユーザー名なし)');apply(titleSet,u,[name||'']);
    var p=make('span','p');text(p,'\u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022');
    add(r,u);add(r,p);
    listen(r,'mousedown',function(e){e.preventDefault()});
    listen(r,'click',function(e){
      if(!e.isTrusted)return;
      if(!g.ok()){text(ht,'もう一度クリックしてください');return}
      post({t:'pwPick',user:name,only:kind==='user'&&!pws().length})});
    add(l,r)};
  for(var i=0;i<users.length;i++)row(users[i]);
  if(pk&&pk.has()){
    var k=make('button','r');apply(typeSet,k,['button']);
    var kt=make('span','u');text(kt,'パスキーでログイン');add(k,kt);
    listen(k,'mousedown',function(e){e.preventDefault()});
    listen(k,'click',function(e){
      if(!e.isTrusted)return;
      if(!g.ok()){text(ht,'もう一度クリックしてください');return}
      removePanel();pk.run()});
    add(l,k)}
  add(box,l);
  add(root,st);add(root,box);
  document.documentElement.appendChild(host);
  g=guard(box);
  panel={host:host,field:field,kind:kind,guard:g};
  place();
  tick=setInterval(place,400)};

var timer=0,req=null;
var scan=function(){pws()};   /* 表示されたパスワード欄を控えるだけ。一覧は、利用者が欄を操作するまで問い合わせない */
var sched=function(){clearTimeout(timer);timer=setTimeout(scan,300)};
var obs=new MutationObserver(sched);
var startObs=function(){if(document.documentElement)obs.observe(document.documentElement,{childList:true,subtree:true})};
startObs();
document.addEventListener('DOMContentLoaded',function(){startObs();sched()});
sched();

/* ユーザー名・メールアドレスの欄にカーソルが入ったときも、保存済みのログイン情報を出す（Edge 標準の「保存されたデータ」の代わり） */
var isUserField=function(el){
  if(!el||el.tagName!=='INPUT'||el.disabled||el.readOnly||!vis(el))return false;
  var ty=(el.type||'text').toLowerCase();
  if(ty!=='text'&&ty!=='email'&&ty!=='tel')return false;
  var ac=(el.getAttribute('autocomplete')||'').toLowerCase();
  if(/username|email|webauthn/.test(ac)||ty==='email')return true;
  if(/search|query/i.test((el.name||'')+' '+(el.id||'')))return false;
  if(/user|login|e-?mail|account|identifier|apple|phone/i.test((el.name||'')+' '+(el.id||'')))return true;
  return !!(el.form&&el.form.querySelector('input[type=password]'))};
/* focus() はページが呼べるので、focusin ではなく、実際のクリックと Tab キーで判断する */
var ask=function(e){
  var t=e.target;
  if(!e.isTrusted||!t||t.tagName!=='INPUT'||t.value||dismissed.has(t)||!vis(t))return;
  var isPw=t.type==='password';
  if(!isPw&&!isUserField(t))return;
  if(panel&&panel.field===t)return;
  req={el:t,kind:isPw?'pw':'user'};
  post({t:'pwReady',user:isPw?userName(t):'',pk:!!(pk&&pk.has())})};
listen(document,'pointerdown',ask);
listen(document,'keyup',function(e){if(e.key==='Tab')ask(e)});
document.addEventListener('focusout',function(e){
  var t=e.target;
  if(panel&&panel.kind==='user'&&panel.field===t)setTimeout(function(){if(panel&&panel.field===t&&document.activeElement!==t)removePanel()},150)},true);

/* 自分で入力し始めたら、パネルは閉じる */
document.addEventListener('input',function(e){
  if(panel&&e.isTrusted&&e.target===panel.field){dismissed.add(panel.field);removePanel()}},true);

wv.addEventListener('message',function(ev){
  var d=ev.data;if(!d)return;
  if(d.o&&/^[\x00-\x7f]*$/.test(d.o)&&d.o!==location.origin)return;   /* 返信の宛先と違うページになっていたら、受け取らない */
  if(d.t==='pwList'){
    var r=req;
    if(!r||!r.el.isConnected||!vis(r.el)||!d.users||(!d.users.length&&!(pk&&pk.has()))||dismissed.has(r.el)||r.el.value)return;
    showPanel(r.el,d.users,d.theme,r.kind);
    return}
  if(d.t==='pwFill'){
    var l=pws(),p=l[0],r2=req,ue=null;
    if(r2&&r2.kind==='user'&&r2.el.isConnected)ue=r2.el;else if(p)ue=userOf(p);
    if(ue&&d.user)setVal(ue,d.user);
    if(p&&d.pass)setVal(p,d.pass);
    if(ue)dismissed.add(ue);
    if(p)dismissed.add(p);
    removePanel()}});
})();
""";
}
