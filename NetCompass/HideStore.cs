using System.IO;

namespace NetCompass;

/// <summary>「選択して要素を非表示」で隠した要素を、サイト（ホスト名）ごとに CSS セレクターで保存する</summary>
public static class HideStore
{
    private static readonly string Path_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "hidden.json");

    private static Dictionary<string, List<string>>? _data;
    private static Dictionary<string, List<string>> Data => _data ??= Load();

    private static readonly DeferredJsonWriter<Dictionary<string, List<string>>> Writer = new(
        Path_, () => Data.ToDictionary(kv => kv.Key, kv => new List<string>(kv.Value)),
        TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));

    private static Dictionary<string, List<string>> Load()
    {
        try
        {
            if (File.Exists(Path_))
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(JsonFile.ReadAllText(Path_)) ?? new();
        }
        catch (Exception ex) { JsonFile.Quarantine(Path_, ex); }
        return new();
    }

    public static List<string> Get(string host) =>
        Data.TryGetValue(host, out var l) ? new List<string>(l) : new List<string>();

    public static void Add(string host, string sel)
    {
        if (sel.Length == 0 || sel.Length > 500 || sel.Contains('{') || sel.Contains('}')) return;
        if (host.Length > 253) return;
        if (!Data.TryGetValue(host, out var l))
        {
            if (Data.Count >= 5000) return;   // ページが作れるホスト数にも上限を付ける
            Data[host] = l = new List<string>();
        }
        if (l.Count >= 200 || l.Contains(sel)) return;
        l.Add(sel);
        Writer.Schedule();
    }

    public static void Remove(string host, string sel)
    {
        if (!Data.TryGetValue(host, out var l) || !l.Remove(sel)) return;
        if (l.Count == 0) Data.Remove(host);
        Writer.Schedule();
    }

    public static void Clear(string host)
    {
        if (Data.Remove(host)) Writer.Schedule();
    }

    public static void Flush() => Writer.Flush();
}
