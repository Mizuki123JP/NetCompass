using System.Windows;

namespace NetCompass;

internal sealed record ToolbarItem(string Id, string Name, string Glyph = "", Action<MainWindow, object, RoutedEventArgs>? Click = null);

internal static class ToolbarCatalog
{
    public static readonly string[] Default = { "back", "forward", "history", "reload", "home", "address", "search", "downloads", "print" };

    public static string NameOf(string id) => IsSeparator(id) ? "区切り線" : All.First(i => i.Id == id).Name;

    // 区切り線は何本でも置ける（sep1, sep2, …）
    public static bool IsSeparator(string id) => id.StartsWith("sep", StringComparison.Ordinal) && int.TryParse(id.AsSpan(3), out _);

    /// <summary>いまの並び（知らない項目や重複は捨て、アドレスバーは必ず入れる）</summary>
    public static List<string> Current()
    {
        var saved = App.Settings.Data.ToolbarItems;
        var list = (saved is { Count: > 0 } ? saved : Default.ToList()).Where(id => IsSeparator(id) || All.Any(i => i.Id == id)).Distinct().ToList();
        if (!list.Contains("address")) list.Add("address");
        return list;
    }

    // ハンドラーは MainWindow の private メソッドなので、MainWindow の中の型として定義する
    public static ToolbarItem[] All => MainWindow.ToolbarItemList;
}
