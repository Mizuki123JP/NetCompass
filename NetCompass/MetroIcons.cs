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

    public static void Apply(ResourceDictionary res, Color accent)
    {
        var face = new Typeface("Segoe MDL2 Assets");
        foreach (var (key, glyph, color) in Defs)
        {
            var brush = new SolidColorBrush(color == null ? accent : (Color)ColorConverter.ConvertFromString("#" + color));
            var text = new FormattedText(char.ConvertFromUtf32(glyph), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, face, 17, brush, 1.0);
            var group = new DrawingGroup();
            // 20x20 の透明な枠を置いて、字形ごとに大きさが変わらないようにする
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
            group.Children.Add(new GeometryDrawing(brush, null, text.BuildGeometry(new Point(1.5, 1.5))));
            var image = new DrawingImage(group);
            image.Freeze();
            res[key] = image;
        }
    }
}
