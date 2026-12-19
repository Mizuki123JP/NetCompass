using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetCompass;

/// <summary>ページに貼り付けたメモ1枚分。位置・大きさはページ（文書）上の CSS px</summary>
public sealed class MemoData
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("w")] public double W { get; set; } = 220;
    [JsonPropertyName("h")] public double H { get; set; } = 160;
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("color")] public string Color { get; set; } = "yellow";
    [JsonPropertyName("font")] public int Font { get; set; } = 14;
    [JsonPropertyName("collapsed")] public bool Collapsed { get; set; }
    [JsonPropertyName("updated")] public long Updated { get; set; }

    public MemoData Clone() => (MemoData)MemberwiseClone();
}

/// <summary>「ページに貼るメモ」を、ページ（URL。# 以降は除く）ごとに保存する（memos.json）</summary>
public static class MemoStore
{
    /// <summary>使える色（名前, 表示名, 背景, 枠・見出し）。メモの右クリックメニューとページ側のスクリプトで共通</summary>
    public static readonly (string Key, string Name, string Back, string Edge)[] Colors =
    {
        ("yellow", "黄色",     "#FFF4B0", "#E2C95A"),
        ("pink",   "ピンク",   "#FFD9E4", "#E39AB0"),
        ("blue",   "水色",     "#D6EAFF", "#88B4E2"),
        ("green",  "緑",       "#DAF3CF", "#93C784"),
        ("purple", "紫",       "#E8DEFF", "#A994DE"),
        ("orange", "オレンジ", "#FFE3C2", "#E3A867"),
        ("white",  "白",       "#FFFFFF", "#B5BDCB"),
    };

    public static readonly (int Size, string Name)[] FontSizes = { (12, "小"), (14, "中"), (18, "大") };

    private const int MaxPerPage = 100;
    private const int MaxPages = 5000;
    private const int MaxText = 20000;

    private static readonly string Path_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "memos.json");

    private static Dictionary<string, List<MemoData>>? _data;
    private static Dictionary<string, List<MemoData>> Data => _data ??= Load();

    private static readonly DeferredJsonWriter<Dictionary<string, List<MemoData>>> Writer = new(
        Path_, () => Data.ToDictionary(kv => kv.Key, kv => kv.Value.Select(m => m.Clone()).ToList()),
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));

    private static Dictionary<string, List<MemoData>> Load()
    {
        try
        {
            if (File.Exists(Path_))
                return JsonSerializer.Deserialize<Dictionary<string, List<MemoData>>>(JsonFile.ReadAllText(Path_)) ?? new();
        }
        catch (Exception ex) { JsonFile.Quarantine(Path_, ex); }
        return new();
    }

    /// <summary>保存に使うページのキー（http/https のみ。# 以降は同じページとみなす）。対象外なら null</summary>
    public static string? PageKey(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return null;
        var key = u.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);
        return key.Length > 2000 ? null : key;
    }

    public static string? HostOf(string? key) =>
        Uri.TryCreate(key, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : null;

    public static List<MemoData> Get(string key) =>
        Data.TryGetValue(key, out var l) ? l.Select(m => m.Clone()).ToList() : new List<MemoData>();

    public static int Count(string key) => Data.TryGetValue(key, out var l) ? l.Count : 0;

    public static int TotalCount => Data.Values.Sum(l => l.Count);

    /// <summary>ページから届いたメモの一覧で、そのページの内容を置き換える（届いた値は検証してから使う）</summary>
    public static void Set(string key, JsonElement memos)
    {
        if (memos.ValueKind != JsonValueKind.Array || memos.GetArrayLength() > MaxPerPage) return;   // 読み込む前に件数を見る
        List<MemoData>? list;
        try { list = memos.Deserialize<List<MemoData>>(); } catch (Exception ignoredEx1) { Program.LogIgnored("MemoStore.Set", ignoredEx1); return; }
        if (list == null) return;

        var clean = new List<MemoData>();
        var ids = new HashSet<string>();
        foreach (var m in list)
        {
            if (clean.Count >= MaxPerPage) break;
            if (m == null || string.IsNullOrEmpty(m.Id) || m.Id.Length > 40 || !ids.Add(m.Id)) continue;
            if (!double.IsFinite(m.X) || !double.IsFinite(m.Y) || !double.IsFinite(m.W) || !double.IsFinite(m.H)) continue;
            m.X = Math.Clamp(Math.Round(m.X), 0, 1_000_000);
            m.Y = Math.Clamp(Math.Round(m.Y), 0, 10_000_000);
            m.W = Math.Clamp(Math.Round(m.W), 120, 1600);
            m.H = Math.Clamp(Math.Round(m.H), 60, 1600);
            m.Text ??= "";
            if (m.Text.Length > MaxText) m.Text = m.Text.Substring(0, MaxText);
            if (!Colors.Any(c => c.Key == m.Color)) m.Color = "yellow";
            if (!FontSizes.Any(f => f.Size == m.Font)) m.Font = 14;
            clean.Add(m);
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

    /// <summary>メモ1枚と、貼られているページのキー（メモの一覧画面用）</summary>
    public sealed record MemoEntry(string Key, MemoData Memo);

    /// <summary>保存されているすべてのメモ（複製。一覧画面で表示するために使う）</summary>
    public static List<MemoEntry> All()
        => Data.SelectMany(kv => kv.Value.Select(m => new MemoEntry(kv.Key, m.Clone()))).ToList();

    /// <summary>指定したメモ（ページのキーとメモの id）を削除する。消えたページの項目も取り除く</summary>
    public static void Remove(IEnumerable<(string Key, string Id)> items)
    {
        bool changed = false;
        foreach (var g in items.GroupBy(i => i.Key))
        {
            if (!Data.TryGetValue(g.Key, out var list)) continue;
            var ids = g.Select(i => i.Id).ToHashSet();
            if (list.RemoveAll(m => ids.Contains(m.Id)) > 0) changed = true;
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
