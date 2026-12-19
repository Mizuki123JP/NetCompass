using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetCompass;

/// <summary>ページのタイトル1件（pagetitles.json の中身）</summary>
public sealed class PageTitleData
{
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("updated")] public long Updated { get; set; }
}

/// <summary>
/// 「ハイライトやメモがあるページ」のタイトルを覚えておく（pagetitles.json）。
/// ハイライト・メモは URL だけで保存されていて、履歴を消すとタイトルが分からなくなるため、
/// スクラップブックでページを見分けられるように、書き込みのあるページに限ってタイトルを控えておく。
/// キーは MemoStore.PageKey と同じ形式。書き込みが無くなったページの分は、スクラップブックを開いたときに片付ける
/// </summary>
public static class PageTitleStore
{
    private const int MaxEntries = 5000;
    private const int MaxTitle = 300;

    private static readonly string Path_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "pagetitles.json");

    private static Dictionary<string, PageTitleData>? _data;
    private static Dictionary<string, PageTitleData> Data => _data ??= Load();

    private static readonly DeferredJsonWriter<Dictionary<string, PageTitleData>> Writer = new(
        Path_, () => Data.ToDictionary(kv => kv.Key, kv => new PageTitleData { Title = kv.Value.Title, Updated = kv.Value.Updated }),
        TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(20));

    private static Dictionary<string, PageTitleData> Load()
    {
        try
        {
            if (File.Exists(Path_))
                return JsonSerializer.Deserialize<Dictionary<string, PageTitleData>>(JsonFile.ReadAllText(Path_)) ?? new();
        }
        catch (Exception ex) { JsonFile.Quarantine(Path_, ex); }
        return new();
    }

    private static string? Clean(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var t = System.Text.RegularExpressions.Regex.Replace(title, @"\s+", " ").Trim();
        return t.Length > MaxTitle ? t.Substring(0, MaxTitle) : t;
    }

    /// <summary>ハイライトかメモがあるページなら、タイトルを覚える（無いページは覚えない。同じ内容なら何もしない）</summary>
    public static void Remember(string? key, string? title)
    {
        if (key == null) return;
        var t = Clean(title);
        if (t == null) return;
        if (HighlightStore.Count(key) == 0 && MemoStore.Count(key) == 0) return;
        // URL そのものがタイトルになっているものは、覚えても役に立たない
        if (t == key || t == UrlHelper.ToDisplay(key)) return;

        if (Data.TryGetValue(key, out var cur))
        {
            if (cur.Title == t) return;
            cur.Title = t;
            cur.Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        else
        {
            if (Data.Count >= MaxEntries)
            {
                var oldest = Data.OrderBy(kv => kv.Value.Updated).First().Key;
                Data.Remove(oldest);
            }
            Data[key] = new PageTitleData { Title = t, Updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        }
        Writer.Schedule();
    }

    public static string? Get(string key)
        => Data.TryGetValue(key, out var d) && d.Title.Length > 0 ? d.Title : null;

    /// <summary>書き込みのあるページ（alive）以外の分を消す</summary>
    public static void Prune(ISet<string> alive)
    {
        var dead = Data.Keys.Where(k => !alive.Contains(k)).ToList();
        if (dead.Count == 0) return;
        foreach (var k in dead) Data.Remove(k);
        Writer.Schedule();
    }

    public static void Flush() => Writer.Flush();
}
