using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetCompass;

/// <summary>
/// ページ内ハイライト（マーカー）1か所分。
/// 位置は「選んだ文字そのもの（text）と、その前後の文字（pre / suf）」で覚える。
/// ページの作りが多少変わっても、同じ文字列を探して引き直せる（空白・改行の違いは無視して探す）
/// </summary>
public sealed class HighlightData
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("color")] public string Color { get; set; } = "yellow";
    [JsonPropertyName("text")] public string Text { get; set; } = "";     // 選んだ文字（空白は1つにまとめてある）
    [JsonPropertyName("pre")] public string Pre { get; set; } = "";       // 直前の文字（空白を除いたもの。同じ文字列が複数あるときの見分け用）
    [JsonPropertyName("suf")] public string Suf { get; set; } = "";       // 直後の文字（同上）
    [JsonPropertyName("created")] public long Created { get; set; }

    public HighlightData Clone() => (HighlightData)MemberwiseClone();
}

/// <summary>「ページ内ハイライト」を、ページ（URL。# 以降は除く）ごとに保存する（highlights.json）。メモ（MemoStore）と同じ仕組み</summary>
public static class HighlightStore
{
    /// <summary>使える色（キー, 表示名, マーカーの色, 縁の色）。ページ側のスクリプトとメニューで共通</summary>
    public static readonly (string Key, string Name, string Back, string Edge)[] Colors =
    {
        ("yellow", "黄色",     "#FFF176", "#D9BE00"),
        ("green",  "緑",       "#A5E6A0", "#5FB35A"),
        ("blue",   "水色",     "#9DD4FF", "#4F9AD6"),
        ("pink",   "ピンク",   "#FFB3D1", "#D86A9A"),
        ("orange", "オレンジ", "#FFCE8A", "#D9922E"),
        ("purple", "紫",       "#D7BFFF", "#9577D6"),
    };

    public const int MaxPerPage = 500;
    private const int MaxPages = 5000;
    private const int MaxText = 5000;
    private const int MaxContext = 64;

    private static readonly string Path_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "highlights.json");

    private static Dictionary<string, List<HighlightData>>? _data;
    private static Dictionary<string, List<HighlightData>> Data => _data ??= Load();

    private static readonly DeferredJsonWriter<Dictionary<string, List<HighlightData>>> Writer = new(
        Path_, () => Data.ToDictionary(kv => kv.Key, kv => kv.Value.Select(m => m.Clone()).ToList()),
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));

    private static Dictionary<string, List<HighlightData>> Load()
    {
        try
        {
            if (File.Exists(Path_))
                return JsonSerializer.Deserialize<Dictionary<string, List<HighlightData>>>(JsonFile.ReadAllText(Path_)) ?? new();
        }
        catch (Exception ex) { JsonFile.Quarantine(Path_, ex); }
        return new();
    }

    public static List<HighlightData> Get(string key) =>
        Data.TryGetValue(key, out var l) ? l.Select(m => m.Clone()).ToList() : new List<HighlightData>();

    public static int Count(string key) => Data.TryGetValue(key, out var l) ? l.Count : 0;

    public static int TotalCount => Data.Values.Sum(l => l.Count);

    /// <summary>ページから届いたハイライトの一覧で、そのページの内容を置き換える（届いた値は検証してから使う）。キーは MemoStore.PageKey と同じ形式</summary>
    public static void Set(string key, JsonElement items)
    {
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > MaxPerPage) return;   // 読み込む前に件数を見る
        List<HighlightData>? list;
        try { list = items.Deserialize<List<HighlightData>>(); } catch (Exception ignoredEx1) { Program.LogIgnored("HighlightStore.Set", ignoredEx1); return; }
        if (list == null) return;

        var clean = new List<HighlightData>();
        var ids = new HashSet<string>();
        foreach (var h in list)
        {
            if (clean.Count >= MaxPerPage) break;
            if (h == null || string.IsNullOrEmpty(h.Id) || h.Id.Length > 40 || !ids.Add(h.Id)) continue;
            h.Text = (h.Text ?? "").Trim();
            if (h.Text.Length == 0) continue;
            if (h.Text.Length > MaxText) h.Text = h.Text.Substring(0, MaxText);
            h.Pre ??= "";
            h.Suf ??= "";
            if (h.Pre.Length > MaxContext) h.Pre = h.Pre.Substring(h.Pre.Length - MaxContext);   // 直前の文字は後ろ側を残す
            if (h.Suf.Length > MaxContext) h.Suf = h.Suf.Substring(0, MaxContext);
            if (!Colors.Any(c => c.Key == h.Color)) h.Color = "yellow";
            if (h.Created < 0) h.Created = 0;
            clean.Add(h);
        }

        if (clean.Count == 0)
        {
            if (Data.Remove(key)) Writer.Schedule();
            return;
        }
        if (!Data.ContainsKey(key) && Data.Count >= MaxPages) return;
        Data[key] = clean;
        Writer.Schedule();
    }

    /// <summary>ハイライト1か所と、引かれているページのキー（スクラップブック用）</summary>
    public sealed record HighlightEntry(string Key, HighlightData Highlight);

    /// <summary>保存されているすべてのハイライト（複製）</summary>
    public static List<HighlightEntry> All()
        => Data.SelectMany(kv => kv.Value.Select(h => new HighlightEntry(kv.Key, h.Clone()))).ToList();

    /// <summary>指定したハイライト（ページのキーとハイライトの id）を削除する。空になったページの項目も取り除く</summary>
    public static void Remove(IEnumerable<(string Key, string Id)> items)
    {
        bool changed = false;
        foreach (var g in items.GroupBy(i => i.Key))
        {
            if (!Data.TryGetValue(g.Key, out var list)) continue;
            var ids = g.Select(i => i.Id).ToHashSet();
            if (list.RemoveAll(h => ids.Contains(h.Id)) > 0) changed = true;
            if (list.Count == 0) Data.Remove(g.Key);
        }
        if (changed) Writer.Schedule();
    }

    public static void Clear(string key)
    {
        if (Data.Remove(key)) Writer.Schedule();
    }

    public static void ClearAll()
    {
        if (Data.Count == 0) return;
        Data.Clear();
        Writer.Schedule();
    }

    public static void Flush() => Writer.Flush();
}
