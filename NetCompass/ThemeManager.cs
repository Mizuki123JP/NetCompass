using System.Windows;
using System.Windows.Media;

namespace NetCompass;

/// <summary>
/// 色のテーマ（標準・クラシックグレー・XP風ブルー・ダーク・MetroUI）。
/// XAML の色はすべて「名前の付いたブラシ」（BandBrush など）か、ThemeColors.xaml の C_色コード を DynamicResource で参照している。
/// テーマを切り替えるときは、その辞書の中のブラシを、テーマに合わせた色の新しいブラシに差し替える（開いている画面もすぐ変わる）。
/// 元の色は初回に記録しておき、切り替えのたびに「元の色」から計算し直す（切り替えを繰り返しても色がずれない）。
/// 対象は Application.Resources と、各ウィンドウの Resources（表示されたときに登録）。色は DynamicResource で参照すること
/// （StaticResource でも、書き換えられるブラシなら変わるが、凍結されたブラシは差し替えになるので変わらない）。
/// 変換のしかた: ①テーマが指定した色に置き換える（Map）→ ②無ければ、色相・彩度・明るさを調整する（Invert=明暗を反転）
/// </summary>
public static class ThemeManager
{
    public static readonly (string Id, string Name)[] Themes =
    {
        ("Standard", "標準（青みのグレー）"),
        ("Classic", "クラシックグレー（従来）"),
        ("Win2000", "クラシックグレー（Win2000風）"),
        ("Luna", "XP風ブルー"),
        ("Dark", "ダーク"),
        ("MetroBlue", "MetroUI（ブルー）"),
        ("MetroTeal", "MetroUI（ティール）"),
        ("MetroGreen", "MetroUI（グリーン）"),
        ("MetroPurple", "MetroUI（パープル）"),
        ("MetroOrange", "MetroUI（オレンジ）"),
        ("MetroMagenta", "MetroUI（マゼンタ）"),
        ("Custom", "カスタム（色相環で選ぶ）..."),
    };

    public static string Current { get; private set; } = "Standard";

    public static bool IsMetro => CurrentTheme?.Accent != null;

    /// <summary>MetroUI のアクセント色（RRGGBB）。ほかのテーマでは null</summary>
    public static string? CurrentAccent => CurrentTheme?.Accent;

    /// <summary>MetroUI のときは、内蔵ページの CSS を合わせる（グラデーションは先頭の色の単色に、フォントは Segoe UI が基本）</summary>
    public static string MetroCss(string html)
    {
        if (!IsMetro) return html;
        html = System.Text.RegularExpressions.Regex.Replace(html, @"linear-gradient\((#[0-9A-Fa-f]+),\s*#[0-9A-Fa-f]+\)", "$1");
        return System.Text.RegularExpressions.Regex.Replace(html, @"font-family:\s*Meiryo[^;}]*",
            "font-family: \"Segoe UI\", \"Yu Gothic UI\", Meiryo, sans-serif");
    }

    /// <summary>
    /// 接続エラー画面と netcompass:// のページ用。MetroCss に加えて、CSS の青系の色をアクセント色と無彩色にし、
    /// 影なし・単色の平らな見た目にする（ドット絵などの style の外の色は変えない）
    /// </summary>
    public static string MetroPageCss(string html)
    {
        if (CurrentTheme?.Accent is not { } accent) return html;
        html = System.Text.RegularExpressions.Regex.Replace(MetroCss(html), @"<style>.*?</style>",
            style => System.Text.RegularExpressions.Regex.Replace(style.Value, @"#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})(?![\w-])", m =>
            {
                var hex = m.Groups[1].Value;
                if (hex.Length == 3) hex = string.Concat(hex.Select(c => new string(c, 2)));
                return "#" + MapHex(hex);
            }), System.Text.RegularExpressions.RegexOptions.Singleline);

        var a = "#" + accent;
        var css = "<style>"
            + "html,body{background:#fff}"
            + "h1,h2{font-family:'Segoe UI Light','Segoe UI','Yu Gothic UI Light',sans-serif;font-weight:300}"
            + "h1,h2,.panel h2{color:" + a + "}"
            + "button,a.btn,form button{border:2px solid #333;background:#fff;color:#333;border-radius:0}"
            + "button:hover,a.btn:hover,a.btn.main,form button,form button:hover{border-color:" + a + ";background:" + a + ";color:#fff}"
            + "a.btn.main:hover,form button:hover{opacity:.85}"
            + "input:focus{outline:0;border-color:" + a + "}"
            + "form,form:focus-within,#sug{box-shadow:none}"
            + "form{border:2px solid #ABABAB}form:focus-within{border-color:" + a + "}"
            + "table,.box,.panel{border-color:#D4D4D4}"
            // ここからポータル（netcompass://newtab）：白地・枠なし。見出しは細字、項目は平らなタイル
            + "body,button,input,select{font-family:'Segoe UI','Yu Gothic UI',sans-serif}"
            + "#top,#bar{background:#fff;border:0}"
            + "#top .in{width:calc(100% - 48px);max-width:912px;padding:36px 0 12px;border-bottom:2px solid " + a + "}"
            + "#top h1{color:#222;font-family:'Segoe UI Light','Yu Gothic UI Light',sans-serif;font-weight:300;font-size:42px}"
            + "#top .hato{margin-bottom:-12px}"   // Noa の足を、見出しの下の線の上にそろえる
            + "#bar .in{padding-top:24px;padding-bottom:8px}"
            + "form button{font-weight:normal;border-width:0}"
            + ".panel{border:0}.panel h2{background:none;border:0;padding:0 0 8px;font-size:24px;font-weight:300}"
            + ".panel ul,.panel ul.chips{padding:0;gap:8px}"
            + ".panel li a,.tiles li a,.chips li a{background:#F2F2F2;border:2px solid transparent;padding:10px 12px}"
            + ".panel li a:hover,.panel li a:focus-visible{background:#E5E5E5;border-color:" + a + "}"
            + ".empty{padding-left:0}"
            + "</style>";
        return html.Replace("</head>", css + "</head>");
    }

    /// <summary>テーマを切り替えたあと（画面側で、コードから設定したアイコンなどを更新するため）</summary>
    public static event Action? Changed;

    private sealed class Theme
    {
        public bool Invert;                 // 明るさを反転する（ダーク）
        public bool W2kFont;                // ウィンドウ全体のフォントも MS UI Gothic（Win2000 の日本語環境）にする
        public bool W2kChrome;              // Windows 2000 風のタイトルバー・立体枠にする（クラシックグレー）
        public string? Accent;              // MetroUI のアクセント色（RRGGBB）。青系の色を、この色と無彩色に置き換える
        public double Sat = 1;              // 彩度の倍率
        public double? Hue;                 // 色相を固定する（グレー系の色味）
        public double? BlueHue;             // 標準の配色の青系（色相180～250）だけを、この色相にする（警告の赤などはそのまま）
        public Dictionary<string, string> Map = new();   // 元の色（RRGGBB）→ 新しい色（RRGGBB）
        public Dictionary<ResourceKey, string> Sys = new();   // Windows 標準の部品（文字入力欄・コンボボックスなど）の色
    }

    private static Dictionary<ResourceKey, string> Win2kSys() => new()
    {
        [SystemColors.WindowBrushKey] = "FFFFFF", [SystemColors.WindowTextBrushKey] = "000000",
        [SystemColors.ControlBrushKey] = "D4D0C8", [SystemColors.ControlTextBrushKey] = "000000",
        [SystemColors.GrayTextBrushKey] = "808080",
        [SystemColors.MenuTextBrushKey] = "000000", [SystemColors.MenuBrushKey] = "D4D0C8",
        [SystemColors.HighlightBrushKey] = "0A246A", [SystemColors.HighlightTextBrushKey] = "FFFFFF",
        [SystemColors.InfoBrushKey] = "FFFFE1", [SystemColors.InfoTextBrushKey] = "000000",
    };

    private static Theme Win2k(bool font) => new()
    {
        Sat = 0.10, Hue = 40, W2kChrome = true, W2kFont = font,
        Map =
        {
            ["EEF2F8"] = "D4D0C8", ["CBD5E5"] = "B8B4AB", ["DDE4F0"] = "CFCBC2",
            ["7F8FA9"] = "808080", ["BDC8D9"] = "9C988F", ["26364F"] = "000000", ["3F5273"] = "404040",
            ["A9C6E8"] = "0A246A", ["E4EBF5"] = "808080", ["16233B"] = "FFFFFF", ["6B778C"] = "D4D0C8",
            ["E4ECF7"] = "D4D0C8", ["CBE0F8"] = "E6E2DA", ["9DBCE3"] = "B0ACA3",
            // スクロールバーは従来の色のまま
            ["F0F0F0"] = "D4D0C8", ["F0F0F1"] = "B8B4AB", ["F0F0F2"] = "808080", ["CDCDCD"] = "B8B4AB", ["CDCDCE"] = "808080", ["DADADA"] = "CFCBC2", ["A6A6A6"] = "CFCBC2", ["8A8A8A"] = "B0ACA3", ["8A8A8B"] = "1A1A1A", ["606060"] = "1A1A1A",
        },
        Sys = Win2kSys(),
    };

    // MetroUI：白と薄いグレーの平らな面に、アクセント色を1色。タイトルバーはアクセント色の単色、文字は白
    private static Theme Metro(string accent)
    {
        var tint = Mix(Parse(accent), Colors.White, 0.80);
        var hover = $"{tint.R:X2}{tint.G:X2}{tint.B:X2}";
        return new()
        {
            Accent = accent,
            Map =
            {
                ["EEF2F8"] = "FFFFFF", ["CBD5E5"] = "E6E6E6", ["DDE4F0"] = "FFFFFF", ["E4EBF5"] = "F2F2F2",
                ["7F8FA9"] = "ABABAB", ["BDC8D9"] = "D4D4D4", ["26364F"] = "1E1E1E", ["16233B"] = "111111",
                ["6B778C"] = "6E6E6E", ["8EA3C4"] = accent, ["A9C6E8"] = hover, ["DCE8F8"] = hover, ["A9C3E8"] = hover,
            },
            Sys =
            {
                [SystemColors.HighlightBrushKey] = accent, [SystemColors.HighlightTextBrushKey] = "FFFFFF",
            },
        };
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static readonly Dictionary<string, Theme> Defs = new()
    {
        ["MetroBlue"] = Metro("0072C6"),
        ["MetroTeal"] = Metro("008272"),
        ["MetroGreen"] = Metro("217346"),
        ["MetroPurple"] = Metro("5C2D91"),
        ["MetroOrange"] = Metro("C74A1B"),
        ["MetroMagenta"] = Metro("B4005A"),
        // クラシックグレー（従来）：v1.3.1 までの、ベージュ寄りのグレーの面と紺色のタイトルバー（標準のタイトルバーの形のまま）
        ["Classic"] = new Theme
        {
            Sat = 0.10, Hue = 40,
            Map =
            {
                ["EEF2F8"] = "D4D0C8", ["CBD5E5"] = "B8B4AB", ["DDE4F0"] = "CFCBC2", ["FFFFFF"] = "F6F4EE",
                ["7F8FA9"] = "808080", ["BDC8D9"] = "9C988F", ["26364F"] = "1A1A1A",
                ["A9C6E8"] = "0A246A", ["E4EBF5"] = "808080", ["16233B"] = "FFFFFF", ["6B778C"] = "D4D0C8",
                ["E4ECF7"] = "D4D0C8", ["CBE0F8"] = "E6E2DA", ["9DBCE3"] = "B0ACA3",
                // スクロールバーは従来の色のまま
                ["F0F0F0"] = "D4D0C8", ["F0F0F1"] = "B8B4AB", ["F0F0F2"] = "808080", ["CDCDCD"] = "B8B4AB", ["CDCDCE"] = "808080", ["DADADA"] = "CFCBC2", ["A6A6A6"] = "CFCBC2", ["8A8A8A"] = "B0ACA3", ["8A8A8B"] = "1A1A1A", ["606060"] = "1A1A1A",
            },
            Sys = Win2kSys(),
        },
        // Windows 2000 風：#D4D0C8 の面、#0A246A→#A6CAF0 のタイトルバー、立体の枠とボタン、MS UI Gothic のフォント
        ["Win2000"] = Win2k(font: true),
        // Windows XP（Luna）風：ベージュの面、青いタイトルバーとタブバー
        ["Luna"] = new Theme
        {
            Map =
            {
                ["EEF2F8"] = "ECE9D8", ["CBD5E5"] = "9DB9EB", ["DDE4F0"] = "C5D5F5", ["7F8FA9"] = "7B96C8",
                ["BDC8D9"] = "ACA899", ["A9C6E8"] = "2A62D3", ["E4EBF5"] = "7F9DDB", ["16233B"] = "FFFFFF", ["6B778C"] = "E4ECFA",
            },
        },
        // 暗いスレート色。明るさを反転したうえで、面どうしの差が出るように主な色は指定する
        ["Dark"] = new Theme
        {
            Invert = true, Sat = 0.85,
            Map =
            {
                ["EEF2F8"] = "2B303B", ["CBD5E5"] = "1E2229", ["DDE4F0"] = "2B303B", ["FFFFFF"] = "3C4455", ["000000"] = "E3E9F3",
                ["26364F"] = "E3E9F3", ["16233B"] = "F0F4FA", ["7F8FA9"] = "596580",
                ["A9C6E8"] = "3A5A8C", ["E4EBF5"] = "262B35",
                ["DCE8F8"] = "4C5A78", ["A9C3E8"] = "6B84B0", ["EAF2FD"] = "4A5873", ["C9DCF3"] = "5A6E96",
                ["F0F0F0"] = "2C2C2C", ["F0F0F1"] = "2C2C2C", ["F0F0F2"] = "2C2C2C", ["CDCDCD"] = "5F5F5F", ["CDCDCE"] = "5F5F5F", ["DADADA"] = "444444", ["A6A6A6"] = "7A7A7A", ["8A8A8A"] = "969696", ["8A8A8B"] = "A8A8A8", ["606060"] = "C8C8C8",
                ["E6F0FC"] = "4A5873", ["D3E4FA"] = "566A90", ["8FB2E3"] = "6B84B0", ["EDEFF3"] = "343B49", ["F7F9FC"] = "363E4D",
            },
            Sys =
            {
                [SystemColors.WindowBrushKey] = "3C4455", [SystemColors.WindowTextBrushKey] = "E3E9F3",
                [SystemColors.ControlBrushKey] = "2B303B", [SystemColors.ControlTextBrushKey] = "E3E9F3",
                [SystemColors.GrayTextBrushKey] = "8591A8",
                [SystemColors.MenuTextBrushKey] = "E3E9F3", [SystemColors.MenuBrushKey] = "2B303B",
            },
        },
    };

    // ───────── カスタム（色相環で選んだ色） ─────────

    private static bool _customDirty;

    /// <summary>カスタムテーマの色を設定する。反映は Apply("Custom") で行う。sat は色相環の中心からの距離（0～1）</summary>
    public static void SetCustom(double hue, double sat)
    {
        Defs["Custom"] = new Theme { BlueHue = hue, Sat = Math.Clamp(sat, 0, 1) * 1.3 };
        _customDirty = true;
    }

    private static readonly ResourceKey[] SystemKeys =
    {
        SystemColors.WindowBrushKey, SystemColors.WindowTextBrushKey, SystemColors.ControlBrushKey,
        SystemColors.ControlTextBrushKey, SystemColors.GrayTextBrushKey,
        SystemColors.MenuTextBrushKey, SystemColors.MenuBrushKey,
        SystemColors.HighlightBrushKey, SystemColors.HighlightTextBrushKey,
        SystemColors.InfoBrushKey, SystemColors.InfoTextBrushKey,
    };

    // ───────── Win2000 風のタイトルバー・枠（クラシックグレー） ─────────

    /// <summary>タイトルバーを Win2000 の既定のグラデーション（紺→水色）にする。false なら単色（スクリーンショットのような紺一色）</summary>
    public static bool ClassicTitleGradient = true;

    /// <summary>テーマごとに上書きする枠・タイトルバーの寸法キー（クラシックを外れたら削除して、CaptionStyle.xaml の既定に戻す）</summary>
    private static readonly string[] ChromeKeys = new string[]
{
        "NcModernVis", "NcClassicVis", "NcTitleHeight", "NcCapW", "NcCapH", "NcCapCloseW", "NcCapMargin",
        "NcCapPanelMargin", "NcCapPanelMaxMargin", "NcCapMaxBtnMargin", "NcFrameThickness", "NcFramePad", "NcMaxPad",
        "NcMiniTitleHeight", "NcMiniCapW", "NcMiniCapH", "NcMiniCloseW", "NcMiniPanelMargin", "NcChipRadius", "NcSwatchRadius",
        "TitleBarActive", "TitleBarInactive", "W2kCloseFg",
        "NcTitleFg", "NcTitleFgInactive", "NcCapFg", "NcCapRadius", "NcCapBorder", "NcCapHoverBorder", "NcCapPressBorder", "NcFrameBrush",
        "NcCloseBorder", "NcCloseHoverBorder", "NcClosePressBorder",
        "NcFileBg", "NcFileFg", "NcStatusBg", "NcMenuOpenEdge", "NcMenuOpenPad", "NcMenuBg", "NcMenuBorder", "NcMenuHoverBg", "NcMenuHoverBorder", "NcMenuOpenBg", "NcMenuOpenBorder", "NcMenuGesture", "NcMenuSep", "NcContextSep", "NcTabFill", "NcTabFillFg", "NcTabMultiBg", "NcTabEdge", "NcTabLine", "NcFlatHoverBg", "NcFlatHoverBorder", "NcNavRing", "NcNavAccent", "NcMetroVis", "NcNonMetroVis", "NcWin8Vis", "NcNotWin8Vis", "NcTitleAlign", "NcTitleMargin", "NcTabLineH", "NcTabH", "NcTabSelH", "NcTabMargin", "NcTabEdgeT", "NcTabSelEdgeT", "NcNewTabMargin", "NcNavBackSize", "NcNavFwdSize", "NcShadowBlur", "NcShadowDepth", "NcShadowOpacity",
        "CapBtnNormal", "CapBtnHover", "CapBtnPressed", "CapCloseNormal", "CapCloseHover", "CapClosePressed",
    }.Concat(MetroIcons.Keys).ToArray();   // MetroUI のアイコンも、外れたら取り除く

    /// <summary>
    /// 独自タイトルバーのウィンドウ（NcWindow スタイル）に、スタイルの中から付ける印。
    /// スタイルが適用された時点（ウィンドウの実体ができる前）に、アイコンとタイトルバーの掴める範囲をテーマに合わせる。
    /// 表示したあとに WindowChrome を付け替えると、最大化で復元したウィンドウが画面の上端・右端からはみ出して見切れるため、
    /// 必ずこの早い時点で行う
    /// </summary>
    public static readonly DependencyProperty AutoChromeProperty =
        DependencyProperty.RegisterAttached("AutoChrome", typeof(bool), typeof(ThemeManager), new PropertyMetadata(false, OnAutoChrome));
    public static bool GetAutoChrome(DependencyObject o) => (bool)o.GetValue(AutoChromeProperty);
    public static void SetAutoChrome(DependencyObject o, bool v) => o.SetValue(AutoChromeProperty, v);

    private static void OnAutoChrome(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window w || e.NewValue is not true) return;
        try { if (w.Icon == null) w.Icon = App.AppIcon; } catch (Exception ignoredEx1) { Program.LogIgnored("ThemeManager.OnAutoChrome", ignoredEx1); }
        ApplyChrome(w);
        if (!_padHooked.TryGetValue(w, out _))
        {
            _padHooked.Add(w, new object());
            w.StateChanged += (_, _) => FixMaximizedPadding(w);
            w.SizeChanged += (_, _) => FixMaximizedPadding(w);
            w.Loaded += (_, _) => FixMaximizedPadding(w);
            RoutedEventHandler? snap = null;
            snap = (_, _) => { w.Loaded -= snap; SnapFlyout.Attach(w); };
            w.Loaded += snap;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, object> _padHooked = new();

    /// <summary>
    /// 最大化したウィンドウは、画面の四辺の外へ少しずつはみ出す（その量は Windows の設定・拡大率で変わる）。
    /// 計算で決めた余白では足りず四辺が見切れたので、実際のはみ出し量を測って、その分だけ内側に余白を取る。
    /// 最大化でないときは、余白の上書きを外す（テンプレートの既定に戻る）
    /// </summary>
    private static void FixMaximizedPadding(Window w)
    {
        try
        {
            if (w.Template?.FindName("Root", w) is not System.Windows.Controls.Border root) return;
            if (GetSystemFrame(w)) { root.ClearValue(System.Windows.Controls.Border.PaddingProperty); return; }
            if (w.WindowState != WindowState.Maximized || w.WindowStyle == WindowStyle.None)
            {
                root.ClearValue(System.Windows.Controls.Border.PaddingProperty);
                return;
            }
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            var wr = NativeScreen.WindowRect(hwnd);
            var work = NativeScreen.WorkRect(hwnd);
            var tx = PresentationSource.FromVisual(w)?.CompositionTarget?.TransformFromDevice;
            if (wr == null || work == null || tx == null) return;
            double l = Math.Max(0, work.Value.Left - wr.Value.Left), t = Math.Max(0, work.Value.Top - wr.Value.Top);
            double r = Math.Max(0, wr.Value.Right - work.Value.Right), b = Math.Max(0, wr.Value.Bottom - work.Value.Bottom);
            var m = tx.Value;
            root.Padding = new Thickness(l * m.M11, t * m.M22, r * m.M11, b * m.M22);
        }
        catch (Exception ex) { Program.LogOnly("ThemeManager.FixMaximizedPadding", ex); }
    }

    private static bool IsW2k => CurrentTheme?.W2kChrome == true;

    // 枠・タイトルバーの高さ（DIP）。クラシックは枠 4px + タイトル 18px、モダンはタイトル 30px
    private static double TitleH => IsW2k ? 18 : 30;
    private static double MiniTitleH => IsW2k ? 20 : 24;

    /// <summary>環境設定を変えたあと、テーマの部品の色・寸法を設定し直す</summary>
    public static void RefreshChromeResources() => ApplyChromeResources(Application.Current.Resources);

    private static void ApplyChromeResources(ResourceDictionary res)
    {
        foreach (var k in ChromeKeys) res.Remove(k);
        MetroIcons.RemoveToolOverrides(res);
        res.Remove(typeof(System.Windows.Controls.ProgressBar));
        res.Remove(typeof(System.Windows.Controls.GroupBox));
        // フォント（MainFont は各ウィンドウが DynamicResource で参照している）
        // MainFont は App.xaml が Application.Resources の直下で定義しているので、Remove せず、毎回値を入れ直す
        // （Remove すると定義ごと消えて、標準テーマでも Windows 既定のフォントになってしまう）
        res["MainFont"] = new FontFamily(CurrentTheme?.W2kFont == true ? "MS UI Gothic, MS PGothic, Meiryo"
            : CurrentTheme?.Accent != null ? "Segoe UI, Yu Gothic UI, Meiryo" : "Meiryo");
        if (CurrentTheme?.Accent is { } accent) { ApplyMetroChrome(res, Parse(accent)); return; }
        if (!IsW2k) return;   // 標準・XP風・ダークは、CaptionStyle.xaml の既定（モダン）のまま

        res["NcModernVis"] = Visibility.Collapsed;
        res["NcClassicVis"] = Visibility.Visible;
        res["NcTitleHeight"] = 18.0;
        res["NcCapW"] = 16.0;
        res["NcCapH"] = 14.0;
        res["NcCapCloseW"] = 16.0;
        res["NcCapMargin"] = new Thickness(2, 0, 0, 0);      // 最小化・最大化は隣どうしくっつけ、閉じるだけ 2px 離す
        res["NcCapPanelMargin"] = new Thickness(0, 2, 2, 0);
        res["NcCapPanelMaxMargin"] = new Thickness(0, 2, 2, 0);
        res["NcCapMaxBtnMargin"] = new Thickness(2, 2, 0, 0);
        res["NcFrameThickness"] = new Thickness(0);
        res["NcFramePad"] = new Thickness(4);
        // 最大化したとき、ウィンドウは画面の外へ「枠 + パディング枠」の分だけはみ出す。
        // 既定の WindowResizeBorderThickness は枠の分しか含まず、タイトルバーの上端と右端が数px見切れるので、非クライアント枠の全体を使う
        res["NcMaxPad"] = new Thickness(Math.Max(SystemParameters.WindowNonClientFrameThickness.Left, SystemParameters.WindowResizeBorderThickness.Left));                 // 立体枠（4px）の内側に中身を置く
        res["NcMiniTitleHeight"] = 20.0;
        res["NcMiniCapW"] = 16.0;
        res["NcMiniCapH"] = 14.0;
        res["NcMiniCloseW"] = 16.0;
        res["NcMiniPanelMargin"] = new Thickness(0, 3, 2, 0);

        Brush active = ClassicTitleGradient
            ? new LinearGradientBrush(Parse("0A246A"), Parse("A6CAF0"), 0.0)
            : new SolidColorBrush(Parse("0A246A"));
        Brush inactive = ClassicTitleGradient
            ? new LinearGradientBrush(Parse("808080"), Parse("C0C0C0"), 0.0)
            : new SolidColorBrush(Parse("808080"));
        active.Freeze(); inactive.Freeze();
        var black = new SolidColorBrush(Colors.Black); black.Freeze();
        res["W2kCloseFg"] = black;
        res["TitleBarActive"] = active;
        res["TitleBarInactive"] = inactive;
    }

    /// <summary>Windows 8 風：中央寄せのタイトル、常に赤い閉じるボタン、色の付いた太い枠・「ファイル」・選択タブ。状態バーは白っぽいグレー</summary>
    private static void ApplyMetroChrome(ResourceDictionary res, Color accent)
    {
        void Paint(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); res[key] = b; }
        Paint("TitleBarActive", accent);
        Paint("TitleBarInactive", Parse("767676"));
        Paint("NcFrameBrush", accent);
        Paint("NcTitleFg", Colors.White);
        Paint("NcTitleFgInactive", Colors.White);
        Paint("NcCapFg", Colors.White);
        foreach (var k in new[] { "NcCapBorder", "NcCapHoverBorder", "NcCapPressBorder", "NcCloseBorder", "NcCloseHoverBorder",
            "NcClosePressBorder", "CapBtnNormal" })
            Paint(k, Colors.Transparent);
        Paint("CapBtnHover", Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        Paint("CapBtnPressed", Color.FromArgb(0x55, 0x00, 0x00, 0x00));
        Paint("CapCloseNormal", Parse("C75050"));
        Paint("CapCloseHover", Parse("E04343"));
        Paint("CapClosePressed", Parse("993D3D"));

        if (App.Settings.Data.MetroFilledFileMenu) { Paint("NcFileBg", accent); Paint("NcFileFg", Colors.White); }
        foreach (var k in new[] { "NcTabFill", "NcTabLine", "NcNavAccent" }) Paint(k, accent);
        Paint("NcTabFillFg", Colors.White);
        Paint("NcStatusBg", Parse("F3F3F3"));
        // メニュー（Office 2013 風）：白地に薄い灰色の 1px の枠。選んでいる項目は、枠なしの淡いアクセント色
        var menuHover = Mix(accent, Colors.White, 0.78);
        res["NcMenuOpenEdge"] = new Thickness(1, 1, 1, 0);   // 下の線は、一覧の上の枠 1 本だけにする
        res["NcMenuOpenPad"] = new Thickness(6, 2, 6, 3);    // 消した線の分を足して、大きさは変えない
        Paint("NcMenuBg", Colors.White);
        Paint("NcMenuBorder", Parse("C6C6C6"));
        Paint("NcMenuHoverBg", menuHover);
        Paint("NcMenuHoverBorder", menuHover);
        Paint("NcMenuOpenBg", Colors.White);          // 開いているメニューの見出しは、一覧とつながって見える白
        Paint("NcMenuOpenBorder", Parse("C6C6C6"));
        Paint("NcMenuGesture", Parse("777777"));
        Paint("NcMenuSep", Parse("E1E1E1"));
        Paint("NcContextSep", Parse("E1E1E1"));
        Paint("NcTabEdge", Parse("9A9A9A"));
        Paint("NcTabMultiBg", Mix(accent, Colors.White, 0.80));   // まとめて選択したタブは淡い色
        Paint("NcFlatHoverBg", Color.FromArgb(0x26, 0x00, 0x00, 0x00));
        Paint("NcFlatHoverBorder", Colors.Transparent);
        Paint("NcNavRing", Parse("333333"));
        res["NcMetroVis"] = Visibility.Visible;
        res["NcNonMetroVis"] = Visibility.Collapsed;
        res["NcTitleAlign"] = HorizontalAlignment.Center;
        res["NcTitleMargin"] = new Thickness(0);   // 左右の空きは TitleHost が、ボタンの実際の幅から決める
        res["NcTabLineH"] = 2.0;
        // タブは選択中もそれ以外も同じ高さにして、下の線（2px）の上に並べる。選択していないタブは白い面に灰色の枠
        res["NcTabH"] = 27.0;
        res["NcTabSelH"] = 27.0;
        res["NcTabMargin"] = new Thickness(0, 0, -1, 2);   // 隣の枠と重ねて、区切り線を 1px にする
        res["NcTabEdgeT"] = new Thickness(1, 1, 1, 0);
        res["NcTabSelEdgeT"] = new Thickness(0);
        res["NcNewTabMargin"] = new Thickness(6, 0, 0, 2);   // ＋の中心をタブの中心に合わせる
        res["NcShadowBlur"] = 0.0;       // 影（ぼかしのグラデーション）も出さない
        res["NcShadowDepth"] = 0.0;
        res["NcShadowOpacity"] = 0.0;
        MetroIcons.Apply(res, accent);
        res["NcNavBackSize"] = 30.0;
        res["NcNavFwdSize"] = 25.0;
        res["NcFrameThickness"] = new Thickness(5, 1, 5, 5);   // 最大化・全画面では、テンプレートが 0 にする

        res["NcCapRadius"] = new CornerRadius(0);
        res["NcCapMargin"] = new Thickness(0);
        if (App.Settings.Data.MetroWin10Caption)
        {
            // Windows 10 型：タイトルバーの高さいっぱい・同じ幅で右上に並べ、閉じるはホバーしたときだけ赤
            res["NcCapW"] = 46.0;
            res["NcCapH"] = 30.0;
            res["NcCapCloseW"] = 46.0;
            res["NcCapPanelMargin"] = new Thickness(0);
            res["NcCapPanelMaxMargin"] = new Thickness(0);
            res["NcCapMaxBtnMargin"] = new Thickness(0);
            Paint("CapCloseNormal", Colors.Transparent);
            Paint("CapCloseHover", Parse("E81123"));
            Paint("CapClosePressed", Parse("F1707A"));
        }
        else
        {
            // Windows 8.1 型の形と大きさ（幅は最小化・最大化が 27、閉じるが 45、高さは 20）。
            // 高さ 30 のタイトルバーの上下中央に置き、記号の高さをタイトルの文字にそろえる
            res["NcCapW"] = 27.0;
            res["NcCapH"] = 20.0;
            res["NcCapCloseW"] = 45.0;
            res["NcCapPanelMargin"] = new Thickness(0, 5, 0, 0);
            res["NcCapPanelMaxMargin"] = new Thickness(0, 5, 5, 0);   // 最大化中も右は通常の枠と同じ 5 空ける（当たり判定は画面の角まで）
            res["NcCapMaxBtnMargin"] = new Thickness(0, 5, 0, 0);
            res["NcWin8Vis"] = Visibility.Visible;
            res["NcNotWin8Vis"] = Visibility.Collapsed;
        }
        res["NcMiniCapW"] = 26.0;
        res["NcMiniCapH"] = 20.0;
        res["NcMiniCloseW"] = 34.0;
        res["NcMiniPanelMargin"] = new Thickness(0, 2, 0, 0);

        // 進み具合のバー・囲み枠・タブグループの名札と色選びも、角のない形にする
        if (Application.Current.TryFindResource("MetroProgressBar") is Style bar) res[typeof(System.Windows.Controls.ProgressBar)] = bar;
        if (Application.Current.TryFindResource("MetroGroupBox") is Style box) res[typeof(System.Windows.Controls.GroupBox)] = box;
        res["NcChipRadius"] = new CornerRadius(0);
        res["NcSwatchRadius"] = new CornerRadius(0);
    }

    /// <summary>独自タイトルバーのウィンドウに付ける WindowChrome（キャプションの高さ・リサイズ枠をテーマに合わせる）</summary>
    /// <summary>Windows 標準のタイトルバーを使っている印（NcWindow のテンプレートが独自タイトルバーを隠す）</summary>
    public static readonly DependencyProperty SystemFrameProperty =
        DependencyProperty.RegisterAttached("SystemFrame", typeof(bool), typeof(ThemeManager), new PropertyMetadata(false));
    public static bool GetSystemFrame(DependencyObject o) => (bool)o.GetValue(SystemFrameProperty);
    public static void SetSystemFrame(DependencyObject o, bool v) => o.SetValue(SystemFrameProperty, v);

    /// <summary>開いているウィンドウに、タイトルバーの設定を反映する</summary>
    public static void ApplyTitleBarStyle()
    {
        foreach (Window w in Application.Current.Windows)
        {
            if (w is MiniViewWindow || w.WindowStyle == WindowStyle.None) continue;
            if (GetSystemFrame(w) == App.Settings.Data.SystemTitleBar) continue;
            bool max = w.IsVisible && w.WindowState == WindowState.Maximized;
            if (max) w.WindowState = WindowState.Normal;
            ApplyChrome(w);
            if (max) w.WindowState = WindowState.Maximized;
            FixMaximizedPadding(w);
        }
    }

    public static System.Windows.Shell.WindowChrome CreateChrome(bool fullScreen) => new()
    {
        CaptionHeight = fullScreen ? 0 : (IsW2k ? 4 + TitleH : TitleH),   // クラシックは上の枠 4px も含めてつかめる
        ResizeBorderThickness = fullScreen ? new Thickness(0) : new Thickness(6),   // 最大化時のはみ出し量がこの値に依存するので、テーマで変えない
        GlassFrameThickness = new Thickness(0),
        CornerRadius = new CornerRadius(0),
        UseAeroCaptionButtons = false,
    };

    private static System.Windows.Shell.WindowChrome CreateMiniChrome() => new()
    {
        CaptionHeight = MiniTitleH + 1,
        ResizeBorderThickness = new Thickness(5),
        GlassFrameThickness = new Thickness(0),
        CornerRadius = new CornerRadius(0),
        UseAeroCaptionButtons = false,
    };

    /// <summary>
    /// ウィンドウのタイトルバーの高さが変わったとき（クラシックとの行き来）に、キャプションとして掴める範囲も合わせ直す。
    /// 合わせ直さないと、タイトルバーの下の細い帯がドラッグ領域になってメニューが押せなくなったり、タイトルバーの下の方が掴めなくなる。
    /// 全画面中（WindowStyle=None）の MainWindow は触らない（全画面を抜けるときに CreateChrome で付け直される）
    /// </summary>
    public static void ApplyChrome(Window w)
    {
        try
        {
            // ドット感のある文字（Win2000 のフォント）は、Display モードで描くと崩れにくい
            TextOptions.SetTextFormattingMode(w, CurrentTheme?.W2kFont == true ? TextFormattingMode.Display : TextFormattingMode.Ideal);
            if (w is MiniViewWindow)
            {
                var want = CreateMiniChrome();
                var cur = System.Windows.Shell.WindowChrome.GetWindowChrome(w);
                if (cur == null || cur.CaptionHeight != want.CaptionHeight)
                    System.Windows.Shell.WindowChrome.SetWindowChrome(w, want);
                return;
            }
            if (w.WindowStyle == WindowStyle.None) return;
            if (!ReferenceEquals(w.Style, Application.Current.TryFindResource("NcWindow"))) return;
            bool system = App.Settings.Data.SystemTitleBar;
            SetSystemFrame(w, system);
            if (system) { System.Windows.Shell.WindowChrome.SetWindowChrome(w, null); return; }
            var c = System.Windows.Shell.WindowChrome.GetWindowChrome(w);
            var n = CreateChrome(false);
            if (c == null || c.CaptionHeight != n.CaptionHeight || c.ResizeBorderThickness != n.ResizeBorderThickness)
                System.Windows.Shell.WindowChrome.SetWindowChrome(w, n);
        }
        catch (Exception ex) { Program.LogOnly("ThemeManager.ApplyChrome", ex); }
    }

    // ───────── 元の色の記録 ─────────
    // 記録するのは、Application.Resources と、Register で登録されたリソース辞書（ウィンドウごとの Resources など）。
    // 辞書は弱い参照で持つので、閉じたウィンドウのものが残り続けることはない

    private abstract class Entry
    {
        private WeakReference<ResourceDictionary> _dict = null!;
        public string Key = "";
        public ResourceDictionary? Dict => _dict.TryGetTarget(out var d) ? d : null;
        public void SetDict(ResourceDictionary d) => _dict = new WeakReference<ResourceDictionary>(d);
    }
    private sealed class BrushEntry : Entry { public Color Orig; }
    private sealed class IconEntry : Entry { public DrawingImage Image = null!; }

    private static List<BrushEntry>? _brushes;
    private static List<IconEntry>? _icons;
    private static readonly Dictionary<SolidColorBrush, Color> IconOrig = new();   // アイコンの中のブラシの、元の色
    // 記録ずみのキー（辞書ごと）。あとから足されたものだけを集め直すため
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ResourceDictionary, HashSet<string>> Seen = new();

    /// <summary>辞書（と、その中に結合された辞書）から、まだ記録していないブラシ・アイコンを集める</summary>
    private static (List<BrushEntry> Brushes, List<IconEntry> Icons) CollectNew(ResourceDictionary root)
    {
        var brushes = new List<BrushEntry>();
        var icons = new List<IconEntry>();
        var visited = new HashSet<ResourceDictionary>();
        void Visit(ResourceDictionary d)
        {
            if (!visited.Add(d)) return;
            var seen = Seen.GetOrCreateValue(d);
            foreach (var key in d.Keys.OfType<string>().ToList())
            {
                if (!seen.Add(key)) continue;
                if (key.StartsWith("W2k", StringComparison.Ordinal)) continue;   // Win2000 の固定色は、テーマで変換しない
                // ApplyChromeResources が Application.Resources の直下に置く上書き分は、色の記録の対象にしない
                // （記録すると、クラシックを外れたあとに上書きが復活してしまう）
                if (ReferenceEquals(d, Application.Current?.Resources) && (ChromeKeys.Contains(key) || MetroIcons.IsToolKey(key))) continue;
                var v = d[key];
                if (v is SolidColorBrush b)
                {
                    var e = new BrushEntry { Key = key, Orig = b.Color };
                    e.SetDict(d);
                    brushes.Add(e);
                }
                else if (v is DrawingImage di)
                {
                    Record(di);
                    var e = new IconEntry { Key = key, Image = di };
                    e.SetDict(d);
                    icons.Add(e);
                }
            }
            foreach (var m in d.MergedDictionaries) Visit(m);
        }
        Visit(root);
        return (brushes, icons);
    }

    private static void Walk(Drawing? d, Action<SolidColorBrush> visit)
    {
        switch (d)
        {
            case DrawingGroup g: foreach (var c in g.Children) Walk(c, visit); break;
            case GeometryDrawing gd:
                if (gd.Brush is SolidColorBrush b) visit(b);
                if (gd.Pen?.Brush is SolidColorBrush pb) visit(pb);
                break;
        }
    }

    private static List<SolidColorBrush> BrushesOf(Drawing? d)
    {
        var list = new List<SolidColorBrush>();
        Walk(d, list.Add);
        return list;
    }

    private static void Record(DrawingImage di) => Walk(di.Drawing, b => { IconOrig.TryAdd(b, b.Color); });

    private static Theme? CurrentTheme => Defs.TryGetValue(Current, out var t) ? t : null;

    /// <summary>
    /// ウィンドウごとの Resources など、Application.Resources の外にあるリソース辞書を、テーマの対象に加える。
    /// すでに別のテーマが選ばれているときは、加えたものにすぐ反映する。
    /// （各ウィンドウの Resources は、表示されたときに App から自動で登録される）
    /// </summary>
    public static void Register(ResourceDictionary? dict)
    {
        if (dict == null || _brushes == null) return;   // 最初の Apply より前は、Apply がまとめて集める
        var (nb, ni) = CollectNew(dict);
        if (nb.Count == 0 && ni.Count == 0) return;
        _brushes.AddRange(nb);
        _icons!.AddRange(ni);
        var theme = CurrentTheme;
        foreach (var b in nb) { try { PaintBrush(b, theme); } catch (Exception ex) { Program.LogOnly("ThemeManager.Register brush " + b.Key, ex); } }
        foreach (var ic in ni) { try { RecolorIcon(ic, theme); } catch (Exception ex) { Program.LogOnly("ThemeManager.Register icon " + ic.Key, ex); } }
    }

    // ───────── 切り替え ─────────

    public static void Apply(string? id)
    {
        if (Application.Current == null) return;
        if (id == "Win2000Font") id = "Win2000";   // 試作版で保存された名前
        if (!Themes.Any(t => t.Id == id)) id = "Standard";
        if (_brushes == null) { _brushes = new(); _icons = new(); }
        else if (id == Current && !(id == "Custom" && _customDirty))
        {
            Register(Application.Current.Resources);   // 同じテーマのままでも、あとから足されたリソースは取り込む
            return;
        }

        // Application.Resources にあとから足されたものも対象にする（初回だけでなく、切り替えのたびに集め直す）
        var (nb, ni) = CollectNew(Application.Current.Resources);
        _brushes!.AddRange(nb);
        _icons!.AddRange(ni);
        _brushes.RemoveAll(b => b.Dict == null);   // 閉じたウィンドウの分は捨てる
        _icons.RemoveAll(i => i.Dict == null);

        Defs.TryGetValue(id!, out var theme);   // 標準は null（元の色のまま）

        // どこかで例外が出ても、あとの処理（システム色・現在のテーマの記録）まで必ず進める。
        // （途中で止まると、色が中途半端なまま「現在のテーマ」が古いままになり、メニューのチェックも文字色も合わなくなる）
        // 先に「現在のテーマ」を記録し、Windows 標準の部品の色（文字入力欄・リストなどの文字色）を設定する
        Current = id!;
        _customDirty = false;
        try
        {
            var res = Application.Current.Resources;
            foreach (var k in SystemKeys) res.Remove(k);
            if (theme != null)
                foreach (var kv in theme.Sys)
                {
                    var sb = new SolidColorBrush(Parse(kv.Value));
                    sb.Freeze();
                    res[kv.Key] = sb;
                }
        }
        catch (Exception ex) { Program.LogOnly("ThemeManager.Apply(Sys)", ex); }
        try { ApplyChromeResources(Application.Current.Resources); }
        catch (Exception ex) { Program.LogOnly("ThemeManager.Apply(Chrome)", ex); }

        foreach (var b in _brushes)
        {
            try { PaintBrush(b, theme); }
            catch (Exception ex) { Program.LogOnly("ThemeManager.PaintBrush " + b.Key, ex); }
        }
        foreach (var ic in _icons)
        {
            try { RecolorIcon(ic, theme); }
            catch (Exception ex) { Program.LogOnly("ThemeManager.RecolorIcon " + ic.Key, ex); }
        }

        // 開いているウィンドウのキャプション（タイトルバーとして掴める範囲）も、新しいタイトルバーの高さに合わせる
        foreach (Window w in Application.Current.Windows)
        {
            // 最大化したまま WindowChrome を付け替えると、はみ出し量の計算が狂うので、一度通常に戻してから付け替える
            if (w.IsVisible && w.WindowState == WindowState.Maximized && w.WindowStyle != WindowStyle.None)
            {
                var before = System.Windows.Shell.WindowChrome.GetWindowChrome(w)?.CaptionHeight;
                ApplyChrome(w);
                if (before != System.Windows.Shell.WindowChrome.GetWindowChrome(w)?.CaptionHeight)
                {
                    w.WindowState = WindowState.Normal;
                    w.WindowState = WindowState.Maximized;
                }
            }
            else ApplyChrome(w);
        }

        try { Changed?.Invoke(); }
        catch (Exception ex) { Program.LogOnly("ThemeManager.Changed", ex); }
    }

    /// <summary>
    /// ブラシの色を、元の色から計算して設定する。
    /// 書き換えられるブラシは、同じブラシの色をそのまま変える（StaticResource で参照している部品も一緒に変わる）。
    /// 凍結されていて書き換えられないときは、新しいブラシに差し替える（DynamicResource で参照している部品だけが変わる）。
    /// 差し替えるブラシは凍結しない（次回からは、書き換えられるように）
    /// </summary>
    private static void PaintBrush(BrushEntry b, Theme? theme)
    {
        var d = b.Dict;
        if (d == null) return;
        var color = theme == null ? b.Orig : Remap(theme, b.Orig);
        if (d[b.Key] is SolidColorBrush cur && !cur.IsFrozen) { cur.Color = color; return; }
        d[b.Key] = new SolidColorBrush(color);
    }

    /// <summary>
    /// アイコンの色を、元の色から計算して書き換える。
    /// 中に凍結されたブラシがあって書き換えられないときは、先に複製に差し替える。
    /// 複製の「元の色」は、複製元で記録していた元の色を引き継ぐ（書き換えの途中の色を、元の色として記録しないため）
    /// </summary>
    private static void RecolorIcon(IconEntry ic, Theme? theme)
    {
        var src = BrushesOf(ic.Image.Drawing);
        // 凍結されたブラシ、または凍結された描画・アイコン本体があるときは、書き換えられないので作り直す。
        // （Clone() は、中の凍結されたブラシを凍結のまま残すことがあるため、使わずに組み立て直す）
        if (ic.Image.IsFrozen || src.Any(b => b.IsFrozen) || !IsDrawingModifiable(ic.Image.Drawing))
        {
            var newDrawing = Rebuild(ic.Image.Drawing);
            var clone = new DrawingImage(newDrawing);
            var cb = BrushesOf(clone.Drawing);
            for (int i = 0; i < cb.Count; i++)
            {
                // 同じ順序で並んでいるので、複製元の同じ位置のブラシの元の色を使う
                var orig = i < src.Count && IconOrig.TryGetValue(src[i], out var o) ? o : cb[i].Color;
                IconOrig.TryAdd(cb[i], orig);
            }
            ic.Image = clone;
            if (ic.Dict is { } d) d[ic.Key] = clone;
        }
        Walk(ic.Image.Drawing, b =>
        {
            if (b.IsFrozen) return;   // 念のため。凍結されたブラシは書き換えない（例外でアプリを止めない）
            if (IconOrig.TryGetValue(b, out var o)) b.Color = theme == null ? o : Remap(theme, o);
        });
    }

    private static bool IsDrawingModifiable(Drawing? d)
    {
        switch (d)
        {
            case null: return true;
            case DrawingGroup g:
                if (g.IsFrozen) return false;
                foreach (var c in g.Children) if (!IsDrawingModifiable(c)) return false;
                return true;
            case GeometryDrawing gd:
                return !gd.IsFrozen && (gd.Pen == null || !gd.Pen.IsFrozen);
            default:
                return !d.IsFrozen;
        }
    }

    /// <summary>描画を、書き換えられる新しいオブジェクトで組み立て直す（ブラシ・ペンも新規に作る。形状は共有でよい）</summary>
    private static Drawing Rebuild(Drawing d)
    {
        switch (d)
        {
            case DrawingGroup g:
                var ng = new DrawingGroup { Opacity = g.Opacity };
                if (g.ClipGeometry != null) ng.ClipGeometry = g.ClipGeometry;
                if (g.Transform != null && g.Transform != Transform.Identity) ng.Transform = g.Transform;
                foreach (var c in g.Children) ng.Children.Add(Rebuild(c));
                return ng;
            case GeometryDrawing gd:
                var n = new GeometryDrawing { Geometry = gd.Geometry };
                n.Brush = gd.Brush is SolidColorBrush sb ? new SolidColorBrush(sb.Color) { Opacity = sb.Opacity } : gd.Brush?.CloneCurrentValue();
                if (gd.Pen is { } pen)
                {
                    n.Pen = new Pen
                    {
                        Brush = pen.Brush is SolidColorBrush pb ? new SolidColorBrush(pb.Color) { Opacity = pb.Opacity } : pen.Brush?.CloneCurrentValue(),
                        Thickness = pen.Thickness,
                        StartLineCap = pen.StartLineCap,
                        EndLineCap = pen.EndLineCap,
                        DashCap = pen.DashCap,
                        LineJoin = pen.LineJoin,
                        MiterLimit = pen.MiterLimit,
                        DashStyle = pen.DashStyle,
                    };
                }
                return n;
            default:
                return d.CloneCurrentValue();
        }
    }

    // ───────── 色の変換 ─────────

    /// <summary>標準の配色の色（RRGGBB）を、今のテーマの色にする（Web ページ側の CSS 用）</summary>
    public static string MapHex(string hex)
    {
        if (CurrentTheme is not { } theme) return hex;
        var c = Remap(theme, Parse(hex));
        return $"{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    private static Color Parse(string hex)
        => (Color)ColorConverter.ConvertFromString("#" + hex);

    private static Color Remap(Theme t, Color c)
    {
        var hex = $"{c.R:X2}{c.G:X2}{c.B:X2}";
        if (t.Map.TryGetValue(hex, out var to))
        {
            var n = Parse(to);
            return Color.FromArgb(c.A, n.R, n.G, n.B);   // 透明度は元のまま
        }
        var (h, s, l) = ToHsl(c);
        if (t.Accent is { } accent) return RemapMetro(Parse(accent), c, h, s, l);
        if (t.Invert) l = 0.10 + 0.82 * (1 - l);
        s = Math.Min(1, s * t.Sat);
        if (t.BlueHue is { } blue && h >= 180 && h <= 250) h = blue;
        return FromHsl(t.Hue ?? h, s, l, c.A);
    }

    /// <summary>
    /// MetroUI：青系の色だけを置き換える。ごく明るい面は無彩色、ホバー・選択の薄い色はアクセントの淡色、
    /// 鮮やかな色はアクセント色、くすんだ色（文字・枠線）はグレー。警告の赤などはそのまま
    /// </summary>
    private static Color RemapMetro(Color accent, Color c, double h, double s, double l)
    {
        if (h < 185 || h > 240 || s < 0.05) return c;
        Color n;
        if (l >= 0.74 && l < 0.93) n = Mix(Colors.White, accent, Math.Clamp((0.96 - l) * 1.4, 0.08, 0.40));
        else if (l < 0.74 && s >= 0.40) n = l < 0.35 ? Mix(accent, Colors.Black, 0.20) : accent;
        else { var v = (byte)Math.Round(l * 255); n = Color.FromRgb(v, v, v); }
        return Color.FromArgb(c.A, n.R, n.G, n.B);
    }

    private static (double H, double S, double L) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, h = 0, s = 0, d = max - min;
        if (d > 1e-9)
        {
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
        }
        return (h, s, l);
    }

    private static Color FromHsl(double h, double s, double l, byte a)
    {
        h = ((h % 360) + 360) % 360;
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        double r, g, b;
        switch ((int)(h / 60))
        {
            case 0: (r, g, b) = (c, x, 0); break;
            case 1: (r, g, b) = (x, c, 0); break;
            case 2: (r, g, b) = (0, c, x); break;
            case 3: (r, g, b) = (0, x, c); break;
            case 4: (r, g, b) = (x, 0, c); break;
            default: (r, g, b) = (c, 0, x); break;
        }
        static byte B(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
        return Color.FromArgb(a, B(r + m), B(g + m), B(b + m));
    }
}

/// <summary>
/// タイトルバーの文字の置き場所。中央寄せ（MetroUI）のときはウィンドウの中央に置き、
/// 右上のボタンに重なるときは左へ寄せる。それ以外のテーマでは、文字の Margin と寄せ方のとおりに置く
/// </summary>
public sealed class TitleHost : System.Windows.Controls.Decorator
{
    private const double Gap = 8;

    /// <summary>右上のボタンが使っている幅</summary>
    public static readonly DependencyProperty ReserveRightProperty =
        DependencyProperty.Register(nameof(ReserveRight), typeof(double), typeof(TitleHost),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));
    public double ReserveRight { get => (double)GetValue(ReserveRightProperty); set => SetValue(ReserveRightProperty, value); }

    private bool Centered => Child is FrameworkElement { HorizontalAlignment: HorizontalAlignment.Center };

    protected override Size MeasureOverride(Size constraint)
    {
        if (!Centered) return base.MeasureOverride(constraint);
        Child.Measure(new Size(Math.Max(0, constraint.Width - ReserveRight - Gap * 2), constraint.Height));
        return Child.DesiredSize;
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (!Centered) return base.ArrangeOverride(arrangeSize);
        double w = Child.DesiredSize.Width;
        double left = Math.Max(Gap, Math.Min((arrangeSize.Width - w) / 2, arrangeSize.Width - ReserveRight - Gap - w));
        Child.Arrange(new Rect(left, 0, w, arrangeSize.Height));
        return arrangeSize;
    }
}
