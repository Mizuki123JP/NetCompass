using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>
/// リーダーモードのページ側スクリプト。
///  ・ページの中から本文らしい部分を探し（段落の文字数・句読点・クラス名・リンクの多さで採点）、読みやすく組み直して全面に重ねる
///  ・ページの CSS の影響を受けないよう、Shadow DOM の中に描く。元のページはそのまま残るので、閉じればすぐ元に戻る
///  ・上のバーから、配色・書体・文字の大きさ・行間・1行の文字数・縦書き・読み上げをその場で変えられる
///  ・その場で変えた見た目は C# 側へ送って、環境設定として保存する（t:'readerPrefs'）
///  ・ページ内ハイライト（HighlightScript）の対象を、本文に切り替えられる（hlSync）。本文に引いたマーカーは、元のページにも反映される
/// </summary>
public static class ReaderScript
{
    public static readonly (string Key, string Label)[] Themes =
    {
        ("Light", "ホワイト"), ("Sepia", "セピア"), ("Gray", "グレー"), ("Dark", "ダーク"), ("Black", "ブラック"), ("Custom", "カスタム"),
    };

    // 書体（CSS 用と WPF のプレビュー用）
    public static readonly (string Key, string Label, string Css, string Wpf)[] Fonts =
    {
        ("Mincho", "明朝体", "\"Yu Mincho\",\"YuMincho\",\"Hiragino Mincho ProN\",\"MS PMincho\",serif", "Yu Mincho, MS PMincho"),
        ("Gothic", "ゴシック体", "\"Yu Gothic Medium\",\"Yu Gothic\",\"YuGothic\",\"Hiragino Sans\",Meiryo,sans-serif", "Yu Gothic UI, Meiryo"),
        ("Meiryo", "メイリオ", "Meiryo,\"Meiryo UI\",sans-serif", "Meiryo, Meiryo UI"),
        ("UD", "BIZ UD ゴシック（読みやすさ重視）", "\"BIZ UDPGothic\",\"BIZ UDGothic\",\"Yu Gothic\",sans-serif", "BIZ UDPGothic, Yu Gothic UI"),
        ("Custom", "指定したフォント", "", ""),
    };

    public static readonly (string Key, string Label)[] Aligns = { ("Justify", "両端揃え"), ("Left", "左揃え（行頭揃え）") };

    private static readonly Dictionary<string, string[]> Palettes = new()
    {
        //                 背景        文字        リンク      薄い文字    罫線・面
        ["Light"] = new[] { "#FFFFFF", "#1F2328", "#0B57D0", "#5F6B7A", "#E6E8EB" },
        ["Sepia"] = new[] { "#F4ECD8", "#3B2F22", "#8A4B08", "#7A6A55", "#E2D5B8" },
        ["Gray"] = new[] { "#E8E9EB", "#26282B", "#1A56B5", "#5D636B", "#D2D4D8" },
        ["Dark"] = new[] { "#1E1F22", "#D9DADC", "#8AB4F8", "#9AA0A6", "#33353A" },
        ["Black"] = new[] { "#000000", "#C9C9C9", "#7FB0FF", "#8A8A8A", "#222222" },
    };

    private static readonly Regex HexColor = new("^#[0-9A-Fa-f]{6}$");
    public static bool IsHex(string? s) => s != null && HexColor.IsMatch(s.Trim());

    /// <summary>配色の5色（背景・文字・リンク・薄い文字・罫線）。カスタムは背景と文字の色から残りを作る</summary>
    public static string[] Palette(string theme, string bg, string fg)
    {
        if (theme != "Custom") return Palettes.TryGetValue(theme, out var p) ? p : Palettes["Sepia"];
        bg = IsHex(bg) ? bg.Trim().ToUpperInvariant() : "#FAF7F0";
        fg = IsHex(fg) ? fg.Trim().ToUpperInvariant() : "#2B2B2B";
        return new[] { bg, fg, fg, Mix(fg, bg, 0.62), Mix(fg, bg, 0.14) };
    }

    private static string Mix(string a, string b, double wa)
    {
        int C(string h, int i) => Convert.ToInt32(h.Substring(1 + i * 2, 2), 16);
        string P(int i) => ((int)Math.Round(C(a, i) * wa + C(b, i) * (1 - wa))).ToString("X2");
        return "#" + P(0) + P(1) + P(2);
    }

    /// <summary>指定フォント名から、CSS を壊す文字を取り除く</summary>
    public static string CleanFontName(string? s) => Regex.Replace(s ?? "", "[\"'\\\\;{}<>]", "").Trim();

    public static string FontCss(string key, string custom)
    {
        if (key == "Custom")
        {
            var name = CleanFontName(custom);
            return name.Length == 0 ? Fonts[0].Css : "\"" + name + "\"," + Fonts[0].Css;
        }
        foreach (var f in Fonts) if (f.Key == key) return f.Css;
        return Fonts[0].Css;
    }

    public static string FontWpf(string key, string custom)
    {
        if (key == "Custom")
        {
            var name = CleanFontName(custom);
            return name.Length == 0 ? Fonts[0].Wpf : name + ", " + Fonts[0].Wpf;
        }
        foreach (var f in Fonts) if (f.Key == key) return f.Wpf;
        return Fonts[0].Wpf;
    }

    /// <summary>上のバーや「Aa」のパネルの色。NetCompass 本体のテーマ（標準・クラシック・XP風・ダーク）の色をそのまま使う</summary>
    private static object ChromeColors() => new
    {
        band = ThemeHex("BandBrush", "#EEF2F8"), edge = ThemeHex("BandEdgeBrush", "#BDC8D9"), line = ThemeHex("LineBrush", "#7F8FA9"),
        face = ThemeHex("C_EEF2F8", "#EEF2F8"), hover = ThemeHex("C_EAF2FD", "#EAF2FD"), hoverEdge = ThemeHex("C_3B6AB0", "#3B6AB0"),
        press = ThemeHex("C_C9DCF3", "#C9DCF3"), accent = ThemeHex("C_2A5090", "#2A5090"),
        text = ThemeHex("NcTextBrush", "#000000"), muted = ThemeHex("C_6B7A94", "#6B7A94"), white = ThemeHex("C_FFFFFF", "#FFFFFF"),
    };

    private static string ThemeHex(string key, string fallback)
    {
        try
        {
            if (System.Windows.Application.Current?.TryFindResource(key) is System.Windows.Media.SolidColorBrush b)
                return $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}";
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("ReaderScript.ThemeHex", ignoredEx1); }
        return fallback;
    }

    /// <summary>ページへ渡す設定（JSON）</summary>
    public static string PrefsJson(SettingsData d, bool allowAuto, bool autoOn, bool later = false)
    {
        var themes = Themes.ToDictionary(t => t.Key, t => Palette(t.Key, d.ReaderBg, d.ReaderFg));
        var fonts = Fonts
            .Where(f => f.Key != "Custom" || CleanFontName(d.ReaderCustomFont).Length > 0)
            .Select(f => new { key = f.Key, label = f.Key == "Custom" ? CleanFontName(d.ReaderCustomFont) : f.Label, css = FontCss(f.Key, d.ReaderCustomFont) });
        return JsonSerializer.Serialize(new
        {
            theme = d.ReaderTheme,
            themes,
            themeNames = Themes.ToDictionary(t => t.Key, t => t.Label),
            font = d.ReaderFont,
            fonts,
            size = d.ReaderFontSize,
            lh = d.ReaderLineHeight,
            width = d.ReaderWidth,
            para = d.ReaderParagraphSpacing,
            align = d.ReaderAlign,
            indent = d.ReaderIndent,
            vertical = d.ReaderVertical,
            images = d.ReaderShowImages,
            links = d.ReaderShowLinks,
            meta = d.ReaderShowMeta,
            rate = d.ReaderSpeechRate,
            allowAuto,
            auto = autoOn,
            later,   // このページが「あとで読む」リストに入っているか
            metro = ThemeManager.IsMetro,
            chrome = ChromeColors(),   // バー・パネルの色（NetCompass のテーマに合わせる）
        });
    }

    /// <summary>リーダーモードを切り替える。結果は "on" / "off" / "none"（本文が見つからない）</summary>
    public static string Toggle(string prefsJson) => "window.__ncReaderPrefs=" + prefsJson + ";" + Js + "window.__ncReader.toggle();";

    /// <summary>リーダーモードで表示する。auto=true のときは、本文らしさの基準を厳しくする（一覧ページなどで勝手に開かないように）</summary>
    public static string Open(string prefsJson, bool auto) =>
        "window.__ncReaderPrefs=" + prefsJson + ";" + Js + "window.__ncReader.open(" + (auto ? "true" : "false") + ");";

    public static string Update(string prefsJson) => "window.__ncReader&&window.__ncReader.update(" + prefsJson + ");";
    public static string Close => "window.__ncReader&&window.__ncReader.close();";
    public static string Escape => "window.__ncReader&&window.__ncReader.esc();";

    /// <summary>ページ側でその場で変えた見た目を、設定に取り込む（範囲外の値は Normalize で直す）</summary>
    public static void ReadPrefs(SettingsData d, JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object) return;
        string? S(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        int? I(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
        bool? B(string n) => p.TryGetProperty(n, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;
        d.ReaderTheme = S("theme") ?? d.ReaderTheme;
        d.ReaderFont = S("font") ?? d.ReaderFont;
        d.ReaderAlign = S("align") ?? d.ReaderAlign;
        d.ReaderFontSize = I("size") ?? d.ReaderFontSize;
        d.ReaderLineHeight = I("lh") ?? d.ReaderLineHeight;
        d.ReaderWidth = I("width") ?? d.ReaderWidth;
        d.ReaderVertical = B("vertical") ?? d.ReaderVertical;
        d.Normalize();
    }

    private const string Css = """
:host{all:initial}
.wrap{position:fixed;inset:0;display:flex;flex-direction:column;background:var(--bg);color:var(--fg);-webkit-font-smoothing:antialiased;color-scheme:light dark;--cb:#EEF2F8;--ce:#BDC8D9;--cl:#7F8FA9;--cf:#EEF2F8;--ch:#EAF2FD;--che:#3B6AB0;--cp:#C9DCF3;--ca:#2A5090;--ct:#000000;--cm:#6B7A94;--cw:#FFFFFF}
.bar{flex:none;position:relative;display:flex;align-items:center;gap:4px;height:34px;padding:0 6px;border-bottom:1px solid var(--ce);background:var(--cb);font:12px/1 Meiryo,"Meiryo UI","Yu Gothic UI",sans-serif;color:var(--ct)}
.bar .t{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--cm);padding:0 8px}
button{all:unset;cursor:default;box-sizing:border-box;height:24px;min-width:24px;padding:0 10px;border:1px solid var(--cl);background:var(--cf);display:inline-flex;align-items:center;justify-content:center;gap:6px;color:var(--ct);font:inherit;white-space:nowrap}
button:hover{border-color:var(--che);background:var(--ch)}
button:active,button[aria-pressed="true"]{border-color:var(--ca);background:var(--cp)}
button[aria-pressed="true"]{font-weight:700}
button:focus-visible{outline:1px dotted var(--ct);outline-offset:-4px}
.x{font-size:16px;padding:0;width:24px}
.prog{position:absolute;left:0;bottom:-1px;height:2px;width:0;background:var(--ca)}
.sc{flex:1;overflow:auto;outline:none}
.doc{box-sizing:content-box;max-width:calc(var(--w) * 1em);margin:0 auto;padding:40px 28px 120px;font-family:var(--font);font-size:var(--size);line-height:var(--lh);text-align:var(--align);overflow-wrap:anywhere;line-break:strict;text-spacing-trim:normal}
.hd{margin-block-end:2em;padding-block-end:1.2em;border-block-end:1px solid var(--line)}
.site{font-size:.8em;color:var(--muted);letter-spacing:.04em;margin-block-end:.5em}
.ttl{font-size:1.65em;line-height:1.45;margin:0 0 .5em;font-weight:700;text-align:start}
.meta{font-size:.8em;color:var(--muted);display:flex;flex-wrap:wrap;gap:.2em 1.2em}
.c p,.c .tp,.c ul,.c ol,.c blockquote,.c pre,.c table,.c figure,.c dl{margin-block:0 var(--ps);margin-inline:0}
.c div{margin:0}
.ind .c p,.ind .c .tp{text-indent:1em}
.c h2,.c h3,.c h4,.c h5,.c h6{line-height:1.45;margin-block:1.8em .7em;text-align:start;font-weight:700;text-indent:0}
.c h2{font-size:1.32em}.c h3{font-size:1.16em}.c h4,.c h5,.c h6{font-size:1.04em}
.c a{color:var(--link);text-decoration:underline;text-decoration-thickness:1px;text-underline-offset:.2em}
.c img{display:block;max-width:100%;height:auto;margin-block:1.2em;margin-inline:auto;border-radius:4px}
.c figcaption{font-size:.82em;color:var(--muted);text-align:center;text-indent:0}
.c blockquote{padding-inline-start:1em;border-inline-start:3px solid var(--line);color:var(--muted)}
.c pre{font:.85em/1.6 Consolas,"BIZ UDGothic",monospace;background:var(--line);padding:1em;border-radius:6px;overflow:auto;white-space:pre;text-align:left;writing-mode:horizontal-tb;text-indent:0}
.c code{font-family:Consolas,"BIZ UDGothic",monospace;font-size:.9em;background:var(--line);padding:.1em .3em;border-radius:3px}
.c pre code{background:none;padding:0}
.c table{border-collapse:collapse;font-size:.9em;display:block;overflow:auto;text-indent:0}
.c td,.c th{border:1px solid var(--line);padding:.4em .6em;text-align:start;vertical-align:top}
.c hr{border:none;border-block-start:1px solid var(--line);margin-block:2em}
.c ul,.c ol{padding-inline-start:1.6em}
.c li{margin-block:.25em}
.c rt{font-size:.5em}
.speak{background:color-mix(in srgb,var(--link) 18%,transparent);border-radius:4px}
.end{margin-block-start:3em;text-align:center;color:var(--muted);font-size:.8em}
.sc.v{display:flex;align-items:center;direction:rtl;overflow-x:auto;overflow-y:hidden}
.v .doc{direction:ltr;writing-mode:vertical-rl;max-width:none;height:min(calc(100% - 72px),calc(var(--w) * 1em));margin:0;padding:36px 56px;flex:none}
.v .c img{max-height:70%;max-width:none;width:auto}
.panel{position:absolute;top:36px;right:6px;width:300px;max-width:calc(100vw - 12px);max-height:calc(100vh - 48px);overflow:auto;box-sizing:border-box;background:var(--cb);color:var(--ct);border:1px solid var(--cl);box-shadow:2px 2px 0 rgba(0,0,0,.28);padding:10px 12px;font:12px/1.5 Meiryo,"Meiryo UI","Yu Gothic UI",sans-serif;display:flex;flex-direction:column;gap:10px;z-index:2}
.panel[hidden]{display:none}
.row{display:flex;align-items:center;gap:8px}
.lb{width:80px;flex:none;color:var(--cm)}
.sw{display:flex;gap:6px;flex-wrap:wrap}
.sw button{width:24px;height:24px;min-width:0;padding:0;font-weight:700}
.sw button[aria-pressed="true"]{outline:2px solid var(--ca);outline-offset:1px}
.step{display:flex;align-items:center;border:1px solid var(--cl);background:var(--cw);flex:1;justify-content:space-between}
.step button,.seg button{border:0;height:22px;background:var(--cf)}
.step button:hover,.seg button:hover{background:var(--ch)}
.step button:active,.seg button[aria-pressed="true"]{background:var(--cp)}
.step span{min-width:56px;text-align:center;font-variant-numeric:tabular-nums}
select{font:inherit;color:var(--ct);background:var(--cw);border:1px solid var(--cl);border-radius:0;height:24px;padding:0 4px;flex:1;min-width:0}
.seg{display:flex;border:1px solid var(--cl);flex:1}
.seg button{flex:1}
.seg button+button{border-left:1px solid var(--cl)}
label.ck{display:flex;align-items:center;gap:8px;cursor:default;accent-color:var(--ca)}
.more{align-self:flex-start;color:var(--ca);text-decoration:underline;border:0;background:none;padding:0 2px;height:20px}
.more:hover{border:0;background:none;color:var(--che)}
.toast{position:absolute;left:50%;bottom:24px;transform:translateX(-50%);background:var(--cw);color:var(--ct);border:1px solid var(--cl);box-shadow:2px 2px 0 rgba(0,0,0,.25);padding:4px 10px;font:12px Meiryo,"Meiryo UI","Yu Gothic UI",sans-serif;opacity:0;transition:opacity .2s;pointer-events:none}
.toast.on{opacity:1}
.metro .bar,.metro .panel,.metro .toast{font-family:"Segoe UI","Yu Gothic UI",Meiryo,sans-serif}
.metro .panel,.metro .toast{box-shadow:none}
.metro button{border-color:transparent;background:transparent}
.metro button:hover{background:var(--ch)}
.metro button:active,.metro button[aria-pressed="true"]{background:var(--ca);color:#fff}
.metro .sw button{border-color:var(--cl)}
.metro .sw button[aria-pressed="true"],.metro .sw button:active{background:transparent;color:inherit}
.metro .c img,.metro .c pre,.metro .c code,.metro .speak{border-radius:0}
""";

    private static readonly string Js = "window.__ncReaderCss=" + JsonSerializer.Serialize(Css) + ";" + """
(function(){
if(window.__ncReader)return;
var prefs=window.__ncReaderPrefs||{};
var host=null,root=null,wrap=null,sc=null,doc=null,content=null,panel=null,prog=null,toastEl=null,topEl=null,info=null;
var saved=null,speaking=false,queue=[],qi=0,lastEsc=0,toastTimer=0;
var NEG=/comment|footer|sidebar|side-?bar|nav|menu|breadcrumb|share|social|sns|related|recommend|ranking|banner|advert|\bads?\b|ad-|promo|sponsor|popup|modal|cookie|subscribe|newsletter|pager|pagination|widget|masthead|header/i;
var POS=/article|body|content|entry|main|post|story|text|blog|honbun|detail/i;
var INL={A:1,SPAN:1,EM:1,STRONG:1,B:1,I:1,FONT:1,CODE:1,RUBY:1,SMALL:1,MARK:1,U:1,SUP:1,SUB:1,Q:1,CITE:1};
var BLOCK={P:'p',H1:'h2',H2:'h2',H3:'h3',H4:'h4',H5:'h5',H6:'h6',UL:'ul',OL:'ol',LI:'li',BLOCKQUOTE:'blockquote',FIGURE:'figure',FIGCAPTION:'figcaption',TABLE:'table',THEAD:'thead',TBODY:'tbody',TFOOT:'tfoot',TR:'tr',TD:'td',TH:'th',DL:'dl',DT:'dt',DD:'dd',CAPTION:'caption'};
var INLINE={EM:'em',I:'em',STRONG:'strong',B:'strong',CODE:'code',SUP:'sup',SUB:'sub',S:'s',DEL:'del',INS:'ins',MARK:'mark',SMALL:'small',KBD:'kbd',Q:'q',CITE:'cite',RUBY:'ruby',RT:'rt',RP:'rp',RB:'rb',ABBR:'abbr',TIME:'time',U:'u'};
var DROP={SCRIPT:1,STYLE:1,NOSCRIPT:1,IFRAME:1,FORM:1,BUTTON:1,INPUT:1,SELECT:1,TEXTAREA:1,NAV:1,ASIDE:1,FOOTER:1,HEADER:1,SVG:1,CANVAS:1,OBJECT:1,EMBED:1,VIDEO:1,AUDIO:1,TEMPLATE:1,DIALOG:1,LINK:1,META:1,LABEL:1,MENU:1,SOURCE:1,MAP:1};

function cls(e){return (typeof e.className==='string'?e.className:'')+' '+(e.id||'')+' '+(e.getAttribute('role')||'');}
function linkDensity(e){var t=(e.textContent||'').length||1,l=0;var as=e.getElementsByTagName('a');for(var i=0;i<as.length;i++)l+=(as[i].textContent||'').length;return l/t;}
function norm(s){return (s||'').replace(/\s+/g,'').toLowerCase();}
function post(o){try{o.src=location.href;window.__ncPost(JSON.stringify(o));}catch(_){}}

function findMain(auto){
  var body=document.body;if(!body)return null;
  var ab=document.querySelector('[itemprop="articleBody"]');
  if(ab&&(ab.textContent||'').trim().length>300)return ab;
  var S=new Map();
  function add(n,v){if(n&&n.nodeType===1&&n!==document.documentElement)S.set(n,(S.get(n)||0)+v);}
  var nodes=body.querySelectorAll('p,pre,blockquote,td,dd,li,div,section,article');
  for(var i=0;i<nodes.length;i++){
    var e=nodes[i],tg=e.tagName,len=0;
    if(tg==='P'||tg==='PRE'||tg==='BLOCKQUOTE')len=(e.textContent||'').trim().length;
    else{for(var c=e.firstChild;c;c=c.nextSibling){if(c.nodeType===3)len+=c.nodeValue.trim().length;else if(c.nodeType===1&&INL[c.tagName])len+=(c.textContent||'').trim().length;}}
    if(len<25)continue;
    var txt=e.textContent||'';
    var s=1+((txt.match(/[、。，．,]/g)||[]).length*0.5)+Math.min(Math.floor(len/80),4);
    var p=e.parentElement,g=p&&p.parentElement;
    add(p,s);add(g,s/2);add(g&&g.parentElement,s/3);
  }
  var best=null,bs=0;
  S.forEach(function(v,n){
    var c=cls(n),s=v;
    if(POS.test(c))s+=25;
    if(NEG.test(c)&&!POS.test(c))s-=25;
    if(n.tagName==='ARTICLE')s+=20;
    if(n.tagName==='MAIN')s+=10;
    if(/^(NAV|ASIDE|FOOTER|HEADER|FORM)$/.test(n.tagName))s-=50;
    s*=1-linkDensity(n);
    if(s>bs){bs=s;best=n;}
  });
  if(!best)return null;
  var raw=S.get(best)||0,par=best.parentElement;
  if(par&&par!==document.body&&par!==document.documentElement){
    var sib=0;for(var k=0;k<par.children.length;k++){var x=par.children[k];if(x!==best&&(S.get(x)||0)>=raw*0.3)sib++;}
    if(sib>0)best=par;
  }
  var tl=(best.textContent||'').trim().length;
  if(tl<(auto?500:140)||(auto&&bs<20))return null;
  return best;
}

function imgSrc(e){
  var s=e.getAttribute('data-src')||e.getAttribute('data-original')||e.getAttribute('data-lazy-src')||e.currentSrc||e.src||'';
  if(!s||/^data:image\/(gif|svg)/.test(s)){var ss=e.getAttribute('data-srcset')||e.srcset;if(ss)s=ss.split(',').pop().trim().split(/\s+/)[0];}
  if(!s)return '';
  try{return new URL(s,location.href).href;}catch(_){return '';}
}
function isNoise(n){
  var c=cls(n);if(!NEG.test(c)||POS.test(c))return false;
  var t=(n.textContent||'').trim().length;
  return t<200||linkDensity(n)>0.3;
}
function build(src,out,depth){
  for(var n=src.firstChild;n;n=n.nextSibling){
    if(n.nodeType===3){out.appendChild(document.createTextNode(n.nodeValue));continue;}
    if(n.nodeType!==1)continue;
    var t=n.tagName.toUpperCase();
    if(DROP[t])continue;
    if(n.hidden||n.getAttribute('aria-hidden')==='true')continue;
    var cs=getComputedStyle(n);
    if(cs.display==='none'||cs.visibility==='hidden')continue;
    if(t==='BR'){out.appendChild(document.createElement('br'));continue;}
    if(t==='HR'){out.appendChild(document.createElement('hr'));continue;}
    if(t==='IMG'){
      if(!prefs.images)continue;
      var w=n.naturalWidth||n.width,h=n.naturalHeight||n.height;
      if((w&&w<48)||(h&&h<48))continue;
      var s=imgSrc(n);if(!s)continue;
      var im=document.createElement('img');im.src=s;im.alt=n.alt||'';im.loading='lazy';im.decoding='async';
      out.appendChild(im);continue;
    }
    if(t==='PRE'){var pr=document.createElement('pre');pr.textContent=n.textContent;out.appendChild(pr);continue;}
    if(depth>0&&isNoise(n))continue;
    if(t==='A'){
      if(prefs.links){
        var a=document.createElement('a'),hr=n.getAttribute('href');
        if(hr&&!/^\s*javascript:/i.test(hr)){try{a.href=new URL(hr,location.href).href;}catch(_){}}
        build(n,a,depth+1);
        if(a.childNodes.length)out.appendChild(a);
      }else build(n,out,depth+1);
      continue;
    }
    var tag=BLOCK[t]||INLINE[t];
    if(tag){
      var el=document.createElement(tag);
      if(t==='TD'||t==='TH'){if(n.colSpan>1)el.colSpan=n.colSpan;if(n.rowSpan>1)el.rowSpan=n.rowSpan;}
      if(t==='OL'&&n.start>1)el.start=n.start;
      build(n,el,depth+1);
      if(el.textContent.trim()||el.querySelector('img'))out.appendChild(el);
      continue;
    }
    if(/^(block|flex|grid|list-item|table|flow-root)/.test(cs.display)){
      var d=document.createElement('div');
      build(n,d,depth+1);
      if(!d.textContent.trim()&&!d.querySelector('img'))continue;
      for(var c=d.firstChild;c;c=c.nextSibling){if(c.nodeType===3&&c.nodeValue.trim()){d.className='tp';break;}}
      out.appendChild(d);
    }else build(n,out,depth+1);
  }
}

function metaContent(sel){var m=document.querySelector(sel);return m?(m.getAttribute('content')||'').trim():'';}
function textOf(sel){var m=document.querySelector(sel);var s=m?(m.textContent||'').replace(/\s+/g,' ').trim():'';return s.length<60?s:'';}
function readInfo(top){
  var h=top.querySelector('h1')||document.querySelector('h1');
  var title=metaContent('meta[property="og:title"]');
  if(h&&(h.textContent||'').trim())title=(h.textContent||'').replace(/\s+/g,' ').trim();
  if(!title)title=document.title||location.hostname;
  var site=metaContent('meta[property="og:site_name"]')||location.hostname.replace(/^www\./,'');
  var by=metaContent('meta[name="author"]')||textOf('[itemprop="author"] [itemprop="name"]')||textOf('[rel="author"]')||textOf('[itemprop="author"]')||textOf('.author')||textOf('.byline');
  var ds=metaContent('meta[property="article:published_time"]')||metaContent('meta[itemprop="datePublished"]');
  if(!ds){var tm=top.querySelector('time[datetime]')||document.querySelector('article time[datetime]');if(tm)ds=tm.getAttribute('datetime');}
  var date='';if(ds){var dt=new Date(ds);if(!isNaN(dt))date=dt.toLocaleDateString('ja-JP',{year:'numeric',month:'long',day:'numeric'});}
  return {title:title,site:site,by:by,date:date};
}

function applyStyle(){
  if(!wrap)return;
  var pal=(prefs.themes&&prefs.themes[prefs.theme])||['#F4ECD8','#3B2F22','#8A4B08','#7A6A55','#E2D5B8'];
  var font='';(prefs.fonts||[]).forEach(function(f){if(f.key===prefs.font)font=f.css;});
  if(!font&&prefs.fonts&&prefs.fonts[0])font=prefs.fonts[0].css;
  var st=wrap.style;
  st.setProperty('--bg',pal[0]);st.setProperty('--fg',pal[1]);st.setProperty('--link',pal[2]);st.setProperty('--muted',pal[3]);st.setProperty('--line',pal[4]);
  st.setProperty('--font',font||'serif');
  wrap.classList.toggle('metro',!!prefs.metro);
  var ch=prefs.chrome;if(ch){[['--cb','band'],['--ce','edge'],['--cl','line'],['--cf','face'],['--ch','hover'],['--che','hoverEdge'],['--cp','press'],['--ca','accent'],['--ct','text'],['--cm','muted'],['--cw','white']].forEach(function(p){if(ch[p[1]])st.setProperty(p[0],ch[p[1]]);});}
  st.setProperty('--size',(prefs.size||18)+'px');
  st.setProperty('--lh',String((prefs.lh||180)/100));
  st.setProperty('--w',String(prefs.width||38));
  st.setProperty('--ps',((prefs.para==null?100:prefs.para)/100)+'em');
  st.setProperty('--align',prefs.align==='Left'?'start':'justify');
  doc.classList.toggle('ind',!!prefs.indent);
  sc.classList.toggle('v',!!prefs.vertical);
  syncPanel();
  syncLater();
  onScroll();
}
function syncLater(){
  var b=wrap&&wrap.querySelector('[data-role="later"]');if(!b)return;
  var on=!!prefs.later;
  b.setAttribute('aria-pressed',String(on));
  b.textContent=on?'✓ あとで読む':'＋ あとで読む';
}

function render(){
  content.textContent='';
  build(topEl,content,0);
  var f=content.querySelector('h2');
  if(f&&norm(f.textContent)===norm(info.title))f.remove();
  var hd=doc.querySelector('.hd');
  hd.textContent='';
  if(prefs.meta){var si=document.createElement('div');si.className='site';si.textContent=info.site;hd.appendChild(si);}
  var h1=document.createElement('h1');h1.className='ttl';h1.textContent=info.title;hd.appendChild(h1);
  if(prefs.meta){
    var m=document.createElement('div');m.className='meta';
    var txt=content.textContent||'';
    var cjk=(txt.match(/[\u3040-\u30ff\u3400-\u9fff\uff66-\uff9f]/g)||[]).length;
    var words=txt.replace(/[\u3040-\u30ff\u3400-\u9fff\uff66-\uff9f]/g,' ').split(/\s+/).filter(function(w){return /\w/.test(w);}).length;
    var mins=Math.max(1,Math.round(cjk/500+words/230));
    [info.by,info.date,'約'+mins+'分で読めます（'+(cjk+words).toLocaleString()+'文字）'].forEach(function(s){if(s){var sp=document.createElement('span');sp.textContent=s;m.appendChild(sp);}});
    hd.appendChild(m);
  }
  wrap.querySelector('.bar .t').textContent=info.site+' — '+info.title;
}

function el(tag,attrs,text){var e=document.createElement(tag);if(attrs)for(var k in attrs)e.setAttribute(k,attrs[k]);if(text!=null)e.textContent=text;return e;}
function btn(label,title,fn){var b=el('button',{type:'button',title:title,'aria-label':title},label);b.addEventListener('click',fn);return b;}

function setPref(k,v){prefs[k]=v;applyStyle();post({t:'readerPrefs',prefs:{theme:prefs.theme,font:prefs.font,size:prefs.size,lh:prefs.lh,width:prefs.width,align:prefs.align,vertical:prefs.vertical}});}
function stepper(label,key,step,min,max,fmt){
  var r=el('div',{class:'row'});r.appendChild(el('span',{class:'lb'},label));
  var s=el('div',{class:'step'}),val=el('span',{'data-k':key});
  s.appendChild(btn('－',label+'を小さく',function(){setPref(key,Math.max(min,(prefs[key]||0)-step));}));
  s.appendChild(val);
  s.appendChild(btn('＋',label+'を大きく',function(){setPref(key,Math.min(max,(prefs[key]||0)+step));}));
  val.dataset.fmt=fmt;r.appendChild(s);return r;
}
function buildPanel(){
  panel=el('div',{class:'panel',role:'dialog','aria-label':'表示の設定'});panel.hidden=true;
  var r=el('div',{class:'row'});r.appendChild(el('span',{class:'lb'},'配色'));
  var sw=el('div',{class:'sw'});
  Object.keys(prefs.themes||{}).forEach(function(k){
    var p=prefs.themes[k],b=btn('あ',(prefs.themeNames&&prefs.themeNames[k])||k,function(){setPref('theme',k);});
    b.dataset.theme=k;b.style.background=p[0];b.style.color=p[1];sw.appendChild(b);
  });
  r.appendChild(sw);panel.appendChild(r);
  r=el('div',{class:'row'});r.appendChild(el('span',{class:'lb'},'書体'));
  var sel=el('select',{'aria-label':'書体'});
  (prefs.fonts||[]).forEach(function(f){var o=el('option',{value:f.key},f.label);sel.appendChild(o);});
  sel.addEventListener('change',function(){setPref('font',sel.value);});
  r.appendChild(sel);panel.appendChild(r);
  panel.appendChild(stepper('文字の大きさ','size',1,12,40,'px'));
  panel.appendChild(stepper('行間','lh',10,120,260,'%'));
  panel.appendChild(stepper('1行の文字数','width',2,20,80,'字'));
  r=el('div',{class:'row'});r.appendChild(el('span',{class:'lb'},'文字揃え'));
  var seg=el('div',{class:'seg'});
  [['Justify','両端'],['Left','左']].forEach(function(a){var b=btn(a[1],a[1]+'揃え',function(){setPref('align',a[0]);});b.dataset.align=a[0];seg.appendChild(b);});
  r.appendChild(seg);panel.appendChild(r);
  r=el('div',{class:'row'});r.appendChild(el('span',{class:'lb'},'方向'));
  seg=el('div',{class:'seg'});
  [[false,'横書き'],[true,'縦書き']].forEach(function(a){var b=btn(a[1],a[1]+'で表示',function(){setPref('vertical',a[0]);});b.dataset.vert=String(a[0]);seg.appendChild(b);});
  r.appendChild(seg);panel.appendChild(r);
  if(prefs.allowAuto){
    var lb=el('label',{class:'ck'}),ck=el('input',{type:'checkbox'});ck.checked=!!prefs.auto;
    ck.addEventListener('change',function(){prefs.auto=ck.checked;post({t:'readerAuto',on:ck.checked});toast(ck.checked?'このサイトは、次から自動でリーダーモードになります':'自動のリーダーモードをやめました');});
    lb.appendChild(ck);lb.appendChild(document.createTextNode('このサイトは常にリーダーモードで開く'));panel.appendChild(lb);
  }
  panel.appendChild(btn('詳しい設定（環境設定）...','環境設定のリーダーモードを開く',function(){post({t:'readerSettings'});})).className='more';
}
function syncPanel(){
  if(!panel)return;
  panel.querySelectorAll('[data-theme]').forEach(function(b){b.setAttribute('aria-pressed',String(b.dataset.theme===prefs.theme));});
  panel.querySelectorAll('[data-align]').forEach(function(b){b.setAttribute('aria-pressed',String(b.dataset.align===(prefs.align==='Left'?'Left':'Justify')));});
  panel.querySelectorAll('[data-vert]').forEach(function(b){b.setAttribute('aria-pressed',String(b.dataset.vert===String(!!prefs.vertical)));});
  panel.querySelectorAll('[data-k]').forEach(function(s){s.textContent=prefs[s.dataset.k]+s.dataset.fmt;});
  var sel=panel.querySelector('select');if(sel)sel.value=prefs.font;
  var vb=wrap.querySelector('[data-role="vert"]');if(vb)vb.setAttribute('aria-pressed',String(!!prefs.vertical));
}

function setLater(on,msg){
  prefs.later=!!on;
  if(window.__ncReaderPrefs)window.__ncReaderPrefs.later=prefs.later;
  syncLater();
  if(msg)toast(msg);
}
// ページ内ハイライト（HighlightScript）に、いまの本文を知らせて、マーカーを引き直してもらう
function hlSync(){try{if(window.__ncHl&&content&&root)window.__ncHl.reader(content,root);}catch(_){}}
function toast(s){if(!toastEl)return;toastEl.textContent=s;toastEl.classList.add('on');clearTimeout(toastTimer);toastTimer=setTimeout(function(){toastEl.classList.remove('on');},2200);}

function onScroll(){
  if(!sc||!prog)return;
  var r;
  if(prefs.vertical){var m=sc.scrollWidth-sc.clientWidth;r=m>0?Math.abs(sc.scrollLeft)/m:1;}
  else{var m2=sc.scrollHeight-sc.clientHeight;r=m2>0?sc.scrollTop/m2:1;}
  prog.style.width=(Math.min(1,Math.max(0,r))*100)+'%';
}
function onWheel(e){
  e.stopPropagation();
  if(!prefs.vertical||e.ctrlKey||e.shiftKey)return;
  if(Math.abs(e.deltaY)>Math.abs(e.deltaX)){sc.scrollLeft-=e.deltaY*(e.deltaMode===1?32:1);e.preventDefault();}
}
function onKey(e){
  if(!host)return;
  if(e.key==='Escape'){esc();e.preventDefault();e.stopImmediatePropagation();return;}
  if(e.ctrlKey||e.altKey||e.metaKey)return;
  e.stopImmediatePropagation();
  if(prefs.vertical&&(e.key==='ArrowDown'||e.key==='ArrowUp'||e.key==='PageDown'||e.key==='PageUp'||e.key===' ')){
    var d=(e.key==='ArrowDown'?60:e.key==='ArrowUp'?-60:(e.key==='PageUp'||(e.key===' '&&e.shiftKey))?-sc.clientWidth*0.9:sc.clientWidth*0.9);
    if(e.target===host&&root.activeElement&&root.activeElement.tagName==='SELECT')return;
    sc.scrollLeft-=d;e.preventDefault();
  }
}
function esc(){
  var now=Date.now();if(now-lastEsc<80)return;lastEsc=now;
  if(panel&&!panel.hidden){panel.hidden=true;wrap.querySelector('[data-role="aa"]').setAttribute('aria-expanded','false');sc.focus({preventScroll:true});}
  else close();
}

function blocks(){
  var all=content.querySelectorAll('h2,h3,h4,h5,h6,p,li,blockquote,pre,figcaption,dd,dt,td,th,div');
  var out=[];
  for(var i=0;i<all.length;i++){var e=all[i];if(e.querySelector('h2,h3,h4,p,li,blockquote,pre,div,td'))continue;if((e.textContent||'').trim())out.push(e);}
  if(!out.length)out=[content];
  var h=doc.querySelector('.ttl');if(h)out.unshift(h);
  return out;
}
function chunks(t){
  t=t.replace(/\s+/g,' ').trim();var out=[],parts=t.split(/(?<=[。．！？!?]|\.\s)/);var cur='';
  parts.forEach(function(p){if((cur+p).length>180&&cur){out.push(cur);cur='';}cur+=p;while(cur.length>180){out.push(cur.slice(0,180));cur=cur.slice(180);}});
  if(cur.trim())out.push(cur);return out;
}
function lang(){
  var l=document.documentElement.lang;if(l)return l;
  var t=(content.textContent||'').slice(0,2000);var j=(t.match(/[\u3040-\u30ff\u3400-\u9fff]/g)||[]).length;
  return j>t.length*0.1?'ja-JP':'en-US';
}
function speak(){
  var sb=wrap.querySelector('[data-role="speak"]');
  if(!('speechSynthesis' in window)){toast('この環境では読み上げを使えません');return;}
  if(speaking){stopSpeak();return;}
  var bl=blocks(),start=0;
  for(var i=0;i<bl.length;i++){var r=bl[i].getBoundingClientRect();if(prefs.vertical?(r.left<sc.clientWidth):(r.bottom>90)){start=i;break;}}
  queue=[];for(var k=start;k<bl.length;k++)chunks(bl[k].textContent||'').forEach(function(c){queue.push({el:bl[k],text:c});});
  if(!queue.length)return;
  qi=0;speaking=true;sb.textContent='停止';sb.setAttribute('aria-pressed','true');
  speechSynthesis.cancel();next();
}
function mark(e){content.querySelectorAll('.speak').forEach(function(x){x.classList.remove('speak');});var h=doc.querySelector('.ttl.speak');if(h)h.classList.remove('speak');if(e)e.classList.add('speak');}
function next(){
  if(!speaking)return;
  if(qi>=queue.length){stopSpeak();return;}
  var it=queue[qi];
  if(!it.el.classList.contains('speak')){mark(it.el);it.el.scrollIntoView({block:'center',inline:'center',behavior:'smooth'});}
  var u=new SpeechSynthesisUtterance(it.text);u.lang=lang();u.rate=(prefs.rate||100)/100;
  var vs=speechSynthesis.getVoices(),lp=u.lang.slice(0,2).toLowerCase();
  for(var i=0;i<vs.length;i++){if(vs[i].lang.toLowerCase().indexOf(lp)===0){u.voice=vs[i];break;}}
  u.onend=function(){qi++;next();};
  u.onerror=function(ev){if(speaking&&ev.error!=='interrupted'&&ev.error!=='canceled'){qi++;next();}};
  speechSynthesis.speak(u);
}
function stopSpeak(){
  speaking=false;try{speechSynthesis.cancel();}catch(_){}
  mark(null);
  var sb=wrap&&wrap.querySelector('[data-role="speak"]');if(sb){sb.textContent='読み上げ';sb.setAttribute('aria-pressed','false');}
}

function open(auto){
  prefs=window.__ncReaderPrefs||prefs;
  if(host)return 'on';
  var top=findMain(!!auto);if(!top)return 'none';
  topEl=top;info=readInfo(top);
  host=document.createElement('nc-reader');
  host.style.cssText='all:initial;position:fixed;inset:0;z-index:2147483647;display:block;';
  root=host.attachShadow({mode:'closed'});
  var st=document.createElement('style');st.textContent=window.__ncReaderCss;root.appendChild(st);
  wrap=el('div',{class:'wrap',role:'document','aria-label':'リーダーモード'});
  var bar=el('div',{class:'bar'});
  var x=btn('×','リーダーモードを終了 (Esc)',close);x.className='x';bar.appendChild(x);
  bar.appendChild(el('span',{class:'t'}));
  var lt=btn('あとで読む','このページをあとで読むリストに入れる／外す (Ctrl+Shift+D)',function(){post({t:'readLater'});});lt.dataset.role='later';bar.appendChild(lt);
  var ll=btn('リスト','あとで読むリストを開く (Ctrl+Shift+L)',function(){post({t:'readLaterList'});});ll.dataset.role='laterlist';bar.appendChild(ll);
  var sb=btn('読み上げ','本文を読み上げる',speak);sb.dataset.role='speak';sb.setAttribute('aria-pressed','false');bar.appendChild(sb);
  var vb=btn('縦書き','縦書きと横書きを切り替える',function(){setPref('vertical',!prefs.vertical);});vb.dataset.role='vert';bar.appendChild(vb);
  var aa=btn('Aa','表示の設定',function(){panel.hidden=!panel.hidden;aa.setAttribute('aria-expanded',String(!panel.hidden));});aa.dataset.role='aa';aa.setAttribute('aria-expanded','false');bar.appendChild(aa);
  prog=el('div',{class:'prog'});bar.appendChild(prog);
  wrap.appendChild(bar);
  sc=el('div',{class:'sc',tabindex:'-1'});
  doc=el('article',{class:'doc'});
  doc.appendChild(el('header',{class:'hd'}));
  content=el('div',{class:'c'});doc.appendChild(content);
  doc.appendChild(el('div',{class:'end'},'— 以上 —'));
  sc.appendChild(doc);wrap.appendChild(sc);
  buildPanel();wrap.appendChild(panel);
  toastEl=el('div',{class:'toast',role:'status'});wrap.appendChild(toastEl);
  root.appendChild(wrap);
  render();
  if(!(content.textContent||'').trim()&&!content.querySelector('img')){host=null;return 'none';}
  saved=[document.documentElement.style.overflow,document.body?document.body.style.overflow:''];
  document.documentElement.style.overflow='hidden';if(document.body)document.body.style.overflow='hidden';
  document.documentElement.appendChild(host);
  applyStyle();
  hlSync();
  sc.addEventListener('scroll',onScroll,{passive:true});
  sc.addEventListener('wheel',onWheel,{passive:false});
  wrap.addEventListener('click',function(e){if(!panel.hidden&&!e.composedPath().some(function(n){return n===panel||(n.dataset&&n.dataset.role==='aa');}))panel.hidden=true;});
  window.addEventListener('keydown',onKey,true);
  sc.focus({preventScroll:true});
  post({t:'readerState',on:true});
  return 'on';
}
function close(){
  if(!host)return;
  stopSpeak();
  window.removeEventListener('keydown',onKey,true);
  try{if(window.__ncHl)window.__ncHl.reader(null);}catch(_){}
  host.remove();host=root=wrap=sc=doc=content=panel=prog=toastEl=null;
  if(saved){document.documentElement.style.overflow=saved[0];if(document.body)document.body.style.overflow=saved[1];saved=null;}
  post({t:'readerState',on:false});
}
function update(p){
  var rebuild=p&&(p.images!==prefs.images||p.links!==prefs.links||p.meta!==prefs.meta||JSON.stringify(p.fonts)!==JSON.stringify(prefs.fonts)||JSON.stringify(p.themes)!==JSON.stringify(prefs.themes));
  prefs=p||prefs;window.__ncReaderPrefs=prefs;
  if(!host)return;
  if(rebuild&&topEl&&topEl.isConnected){
    stopSpeak();render();
    var old=panel;buildPanel();wrap.replaceChild(panel,old);
    hlSync();
  }
  applyStyle();
}
window.__ncReader={
  open:open,close:close,update:update,esc:esc,setLater:setLater,
  toggle:function(){if(host){close();return 'off';}return open(false);},
  isOn:function(){return !!host;},
  hl:hlSync
};
})();
""";
}
