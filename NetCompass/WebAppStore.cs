using System.IO;
using System.Text.Json;

namespace NetCompass;

/// <summary>アプリとしてインストールしたサイト（PWA）1件分</summary>
public class WebAppEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>アプリを開いたときに最初に表示するページ（manifest の start_url）</summary>
    public string StartUrl { get; set; } = "";
    /// <summary>アプリの範囲（manifest の scope）。この外のページを開いているときは、アドレスを帯に出して知らせる</summary>
    public string Scope { get; set; } = "";
    /// <summary>manifest の theme_color（#RRGGBB）。無ければ空</summary>
    public string ThemeColor { get; set; } = "";
    public DateTime InstalledAt { get; set; } = DateTime.Now;
    // 前回閉じたときのウィンドウの位置と大きさ（0 は未保存）
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>
/// アプリとしてインストールしたサイトの一覧（webapps.json）と、アプリのアイコン（WebApps\ID.ico）を管理する。
/// 件数は少なく、変わるのはインストール・アンインストールと、アプリのウィンドウを閉じたときだけなので、その場で保存する
/// </summary>
public static class WebAppStore
{
    private static readonly string FilePath = Path.Combine(JsonFile.Dir, "webapps.json");
    public static readonly string IconDir = Path.Combine(JsonFile.Dir, "WebApps");
    private static readonly object Gate = new();
    private static List<WebAppEntry>? _items;

    public const string ArgPrefix = "--app=";

    private static List<WebAppEntry> Items
    {
        get
        {
            if (_items != null) return _items;
            try
            {
                if (File.Exists(FilePath))
                    _items = JsonSerializer.Deserialize<List<WebAppEntry>>(JsonFile.ReadAllText(FilePath)) ?? new();
            }
            catch (Exception ex) { JsonFile.Quarantine(FilePath, ex); Program.LogIgnored("WebAppStore.Load", ex); }
            return _items ??= new();
        }
    }

    public static List<WebAppEntry> All() { lock (Gate) return Items.OrderBy(a => a.Name, StringComparer.CurrentCulture).ToList(); }

    public static WebAppEntry? Find(string id) { lock (Gate) return Items.FirstOrDefault(a => a.Id == id); }

    /// <summary>同じ開始ページ・範囲でインストール済みのアプリ（入れ直しのとき、同じIDを使い続けるため）</summary>
    public static WebAppEntry? FindByUrl(string startUrl, string scope)
    {
        lock (Gate) return Items.FirstOrDefault(a =>
            string.Equals(a.StartUrl, startUrl, StringComparison.OrdinalIgnoreCase)
            || string.Equals(a.Scope, scope, StringComparison.OrdinalIgnoreCase));
    }

    public static void AddOrUpdate(WebAppEntry e)
    {
        lock (Gate)
        {
            Items.RemoveAll(a => a.Id == e.Id);
            Items.Add(e);
            SaveLocked();
        }
    }

    public static void Remove(string id)
    {
        lock (Gate)
        {
            Items.RemoveAll(a => a.Id == id);
            SaveLocked();
        }
        try { if (File.Exists(IconPath(id))) File.Delete(IconPath(id)); } catch (Exception ex) { Program.LogIgnored("WebAppStore.Remove", ex); }
    }

    /// <summary>ウィンドウを閉じたときの位置と大きさを覚える</summary>
    public static void SaveBounds(string id, double left, double top, double width, double height, bool maximized)
    {
        lock (Gate)
        {
            var a = Items.FirstOrDefault(x => x.Id == id);
            if (a == null) return;
            a.Left = left; a.Top = top; a.Width = width; a.Height = height; a.Maximized = maximized;
            SaveLocked();
        }
    }

    public static string IconPath(string id) => Path.Combine(IconDir, id + ".ico");

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>コマンドライン引数（--app=ID）から、アプリのIDを取り出す</summary>
    public static string? ParseArg(string arg)
        => arg.StartsWith(ArgPrefix, StringComparison.Ordinal) && arg.Length > ArgPrefix.Length ? arg[ArgPrefix.Length..].Trim() : null;

    /// <summary>
    /// URLが、アプリの範囲（scope）の中か。範囲はアドレスの前方一致で比べる（Chrome などの PWA と同じ考え方）。
    /// オリジン（スキーム・ホスト・ポート）は大文字・小文字を区別しない
    /// </summary>
    public static bool InScope(WebAppEntry app, string? url)
    {
        if (string.IsNullOrEmpty(url)) return true;
        if (url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !Uri.TryCreate(app.Scope, UriKind.Absolute, out var s)) return false;
        if (!string.Equals(u.Scheme, s.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(u.Host, s.Host, StringComparison.OrdinalIgnoreCase) || u.Port != s.Port) return false;
        return u.AbsolutePath.StartsWith(s.AbsolutePath, StringComparison.Ordinal);
    }

    private static void SaveLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_items ?? new(), new JsonSerializerOptions { WriteIndented = true });
            JsonFile.WriteAtomic(FilePath, json);
        }
        catch (Exception ex) { Program.LogIgnored("WebAppStore.Save", ex); }
    }
}
