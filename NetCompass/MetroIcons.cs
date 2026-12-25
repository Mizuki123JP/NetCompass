using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NetCompass;

/// <summary>
/// MetroUI テーマのアイコン（単色の平らな形）。Windows 10 / 11 に入っている Segoe MDL2 Assets の字形から作る。
/// ThemeManager が Application.Resources の直下に置いて Icons.xaml の同じキーを上書きし、ほかのテーマでは取り除く
/// </summary>
internal static class MetroIcons
{
    private const string Ink = "333333";

    // (キー, 字形, 色)。色が null のものはアクセント色（オンの状態）
    private static readonly (string Key, int Glyph, string? Color)[] Defs =
    {
        ("IconHome", 0xE80F, Ink), ("IconRefresh", 0xE72C, Ink), ("IconStop", 0xE711, Ink),
        ("IconDownload", 0xE896, Ink), ("IconPrint", 0xE749, Ink), ("IconSearch", 0xE721, Ink),
        ("IconNewTab", 0xE710, Ink), ("IconDown", 0xE70D, Ink), ("IconUp", 0xE70E, Ink), ("IconClose", 0xE8BB, Ink),
        ("IconLock", 0xE72E, Ink), ("IconUnlock", 0xE785, Ink),
        ("IconStar", 0xE734, Ink), ("IconStarOn", 0xE735, null),
        ("IconReader", 0xE8A5, Ink), ("IconReaderOn", 0xE8A5, null),
        ("IconReadLater", 0xE823, Ink), ("IconReadLaterOn", 0xE823, null),
        ("IconFolder", 0xE8B7, "C99A2E"), ("IconZoneWarn", 0xE7BA, "C75B12"), ("IconZoneFile", 0xE8A5, Ink),
    };

    public static IEnumerable<string> Keys => Defs.Select(d => d.Key);

    // ───────── ツールバーに足せるボタンのアイコン ─────────

    /// <summary>ほかのテーマでの色（Icons.xaml の単色アイコンと同じ）。ThemeManager がテーマに合わせて変換する</summary>
    private const string ToolInk = "4F5967";

    private static ResourceDictionary? _toolIcons;

    private static IEnumerable<ToolbarItem> ToolItems => ToolbarCatalog.All.Where(i => i.Click != null);

    private const string ToolPrefix = "IconTool_";

    public static string ToolKey(string id) => ToolPrefix + id;

    // 追加ボタンのキーは ChromeKeys に並べない（ThemeManager の初期化で MainWindow の初期化まで走らないように、前置きで見分ける）
    public static bool IsToolKey(string key) => key.StartsWith(ToolPrefix, StringComparison.Ordinal);

    /// <summary>MetroUI の上書き分を取り除く</summary>
    public static void RemoveToolOverrides(ResourceDictionary res)
    {
        foreach (var k in res.Keys.OfType<string>().Where(IsToolKey).ToList()) res.Remove(k);
    }

    /// <summary>追加ボタンのアイコンを、ほかのアイコンと同じ画像のリソースとして用意する（最初の1回だけ）</summary>
    public static void EnsureToolIcons()
    {
        if (_toolIcons != null) return;
        _toolIcons = new ResourceDictionary();
        var color = (Color)ColorConverter.ConvertFromString("#" + ToolInk);
        foreach (var item in ToolItems)
            _toolIcons[ToolKey(item.Id)] = Create(item.Glyph[0], new SolidColorBrush(color));
        Application.Current.Resources.MergedDictionaries.Add(_toolIcons);
        ThemeManager.Register(_toolIcons);   // いまのテーマの色にする
    }

    public static void Apply(ResourceDictionary res, Color accent)
    {
        SolidColorBrush Brush(string? color)
            => new(color == null ? accent : (Color)ColorConverter.ConvertFromString("#" + color));
        foreach (var (key, glyph, color) in Defs)
        {
            var image = Create(glyph, Brush(color));
            image.Freeze();
            res[key] = image;
        }
        foreach (var item in ToolItems)
        {
            var image = Create(item.Glyph[0], Brush(Ink));
            image.Freeze();
            res[ToolKey(item.Id)] = image;
        }
    }

    private static DrawingImage Create(int glyph, SolidColorBrush brush)
    {
        var face = new Typeface("Segoe MDL2 Assets");
        var text = new FormattedText(char.ConvertFromUtf32(glyph), CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, face, 17, brush, 1.0);
        var group = new DrawingGroup();
        // 20x20 の透明な枠を置いて、字形ごとに大きさが変わらないようにする
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
        group.Children.Add(new GeometryDrawing(brush, null, text.BuildGeometry(new Point(1.5, 1.5))));
        return new DrawingImage(group);
    }
}
