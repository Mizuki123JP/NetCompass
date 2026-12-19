namespace NetCompass;

/// <summary>エラー画面のハト（Noa）をクリックすると遊べるミニゲーム（ドット絵のパンくず集め。上下に動いて、パンくずを取りトゲ玉をよける）。ハトがいる位置でそのまま始まる。画面は内部解像度 192x32 のドット（3倍表示）</summary>
public static class MascotGame
{
    public const string Css = """
.box .hato{cursor:pointer;}
.gh{margin:6px 0 0;font-size:11px;color:#6B7A94;}
.gm{display:none;position:relative;z-index:1;margin:20px 0 -1px;line-height:0;}
.gm canvas{display:block;width:100%;height:auto;image-rendering:pixelated;image-rendering:crisp-edges;touch-action:manipulation;user-select:none;cursor:pointer;}
""";

    public const string Html = """
<p class="gh">Noa（ハト）をクリックすると、ミニゲームで遊べます（↑↓キー／マウス移動でパンくずを集める、Esc で閉じる）</p>
""";

    public const string Panel = """
<div class="gm" id="gm"><canvas id="gc" width="192" height="32"></canvas></div>
""";

    public const string Js = """
(function(){
var W=192,GY=32,BX=177,SP=2.4;
var gm=document.getElementById('gm'),cv=document.getElementById('gc'),hato=document.querySelector('.box .hato');
if(!gm||!cv||!hato)return;
var cx=cv.getContext('2d');cx.imageSmoothingEnabled=false;
hato.title='Noa（クリックでミニゲーム）';
// ハトのドット（既存のデザインそのまま）。a=灰 g=濃灰 k=目 b/B=首の青 o=足
var PAL={a:'#a2a2a2',g:'#6c6c6c',k:'#000',b:'#306eb6',B:'#5087c7',o:'#f4a13a'};
var SPR={
stand:'..........|..........|.aaa......|.kaa......|.aaaaaaaa.|..bBaaagg.|..aaagga..|....aaa...|......o...'.split('|'),
fly:'......gg..|.....ggg..|.aaa.ggg..|.kaaaagg..|.aaaaaaaaa|..bBaaaagg|..aaaaaaa.|....aaa...|..........'.split('|')};
// パンくず（取ると +1）とトゲ玉（当たるとゲームオーバー）。左から右へ流れてくる
var CRUMB=['.#.','###','.#.'],SPIKE=['..#..','.###.','#####','.###.','..#..'];
var DIG='###|#.#|#.#|#.#|###,.#.|##.|.#.|.#.|###,###|..#|###|#..|###,###|..#|###|..#|###,#.#|#.#|###|..#|..#,###|#..|###|..#|###,###|#..|###|#.#|###,###|..#|..#|..#|..#,###|#.#|###|#.#|###,###|#.#|###|..#|###'.split(',').map(function(d){return d.split('|');});
var st,bird,items,speed,tick,over_t,clouds,score,dist,lastSpike,tgt,dir=0,raf=0,last=0,acc=0,open=false;
function R(x,y,w,h,c){cx.fillStyle=c;cx.fillRect(x|0,y|0,w,h);}
function spr(rows,x,y,pal,col){for(var j=0;j<rows.length;j++)for(var i=0;i<rows[j].length;i++){var c=rows[j][i];if(c!=='.')R(x+i,y+j,1,1,pal?pal[c]:col);}}
function num(n,x,y,c){String(n).split('').forEach(function(d,i){spr(DIG[+d],x+i*4,y,null,c);});}
function reset(){st='ready';bird={y:(GY-9)/2};items=[];speed=1.8;tick=0;over_t=0;score=0;dist=0;lastSpike=false;tgt=null;
  clouds=[{x:30,y:4},{x:100,y:10},{x:150,y:2}];}
function act(){
  if(st==='ready')st='play';
  else if(st==='over'&&over_t>25){reset();st='play';}}
function spawn(){
  var spike=!lastSpike&&Math.random()<.3,n=spike?1:1+((Math.random()*3)|0),s=spike?5:3,y=(Math.random()*(GY-s+1))|0;
  for(var k=0;k<n;k++)items.push({x:-s-k*7,y:y,s:s,spike:spike});
  lastSpike=spike;dist=-(n-1)*7;}
function step(){
  tick++;
  for(var i=0;i<clouds.length;i++){clouds[i].x+=.2;if(clouds[i].x>W+4)clouds[i].x=-12;}
  if(st==='ready')return;
  if(st==='over'){over_t++;return;}
  speed=Math.min(3,speed+.0007);
  if(dir)bird.y+=dir*SP;
  else if(tgt!==null)bird.y=tgt;
  bird.y=Math.max(0,Math.min(GY-9,bird.y));
  dist+=speed;
  if(tick>30&&dist>=48+speed*8+Math.random()*30)spawn();
  var bx=BX+1,by=bird.y+2,bw=8,bh=6;
  for(var i=items.length-1;i>=0;i--){
    var o=items[i];o.x+=speed;
    if(o.x>W){items.splice(i,1);continue;}
    var m=o.spike?1:0;
    if(bx+bw>o.x+m&&bx<o.x+o.s-m&&by+bh>o.y+m&&by<o.y+o.s-m){
      if(o.spike){st='over';over_t=0;}else{items.splice(i,1);score++;}}}
}
function draw(){
  cx.clearRect(0,0,W,GY);
  for(var i=0;i<clouds.length;i++){var c=clouds[i],x=c.x|0,y=c.y;R(x+2,y,5,1,'#d5dbe6');R(x,y+1,10,1,'#d5dbe6');R(x+3,y+2,5,1,'#e3e8f0');}
  for(var i=0;i<items.length;i++){var o=items[i];spr(o.spike?SPIKE:CRUMB,Math.round(o.x),o.y,null,o.spike?'#535353':'#d9a35b');}
  num(score,2,2,'#535353');
  // ゲームオーバー直後はハトが点滅する
  if(st!=='over'||over_t>40||((over_t>>3)&1)===0)
    spr(st==='play'&&((tick>>3)&1)?SPR.fly:SPR.stand,BX,Math.round(bird.y),PAL);
}
function loop(t){
  raf=requestAnimationFrame(loop);
  if(!last)last=t;acc+=Math.min(t-last,100);last=t;
  while(acc>=16.667){step();acc-=16.667;}
  draw();}
function show(v){
  open=v;gm.style.display=v?'block':'none';hato.style.visibility=v?'hidden':'';dir=0;lastY=null;
  if(v){reset();last=0;acc=0;raf=requestAnimationFrame(loop);}
  else{cancelAnimationFrame(raf);raf=0;}}
var lastY=null;
// 欄をクリックしたときだけカーソルの位置に合わせ、あとはカーソルが動いた分だけハトを動かす（欄の外でも効く）
function snap(e){var r=cv.getBoundingClientRect();tgt=Math.max(0,Math.min(GY-9,(e.clientY-r.top)/r.height*GY-4.5));lastY=e.clientY;dir=0;}
function mv(e){var y=e.clientY;if(lastY!==null){var r=cv.getBoundingClientRect();if(tgt===null)tgt=bird.y;tgt=Math.max(0,Math.min(GY-9,tgt+(y-lastY)*GY/r.height));dir=0;}lastY=y;}
window.__ncGameClose=function(){if(open)show(false);};
hato.addEventListener('click',function(){show(!open);});
document.addEventListener('pointermove',function(e){if(open)mv(e);});
cv.addEventListener('pointerdown',function(e){e.preventDefault();try{cv.setPointerCapture(e.pointerId);}catch(_){}snap(e);act();});
document.addEventListener('keydown',function(e){
  if(!open)return;
  if(e.code==='Escape'){show(false);return;}
  var u=e.code==='ArrowUp'||e.code==='KeyW',d=e.code==='ArrowDown'||e.code==='KeyS';
  if(u||d||e.code==='Space'){e.preventDefault();
    if(u||d){dir=u?-1:1;tgt=null;}
    if(!e.repeat)act();}});
document.addEventListener('keyup',function(e){
  if((e.code==='ArrowUp'||e.code==='KeyW')&&dir<0)dir=0;
  if((e.code==='ArrowDown'||e.code==='KeyS')&&dir>0)dir=0;});
document.addEventListener('visibilitychange',function(){if(open&&document.hidden){cancelAnimationFrame(raf);raf=0;}else if(open&&!raf){last=0;acc=0;raf=requestAnimationFrame(loop);}});
})();
""";
}
