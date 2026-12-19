using System.IO;
using System.Text.Json;

namespace NetCompass;

/// <summary>タブセットの中の1つのタブ（URL・タイトル・ピン留め・所属グループ）</summary>
public class TabSetItem
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Pinned { get; set; }
    /// <summary>所属グループ（TabSet.Groups の番号。無所属は -1）</summary>
    public int Group { get; set; } = -1;
    /// <summary>保護されたタブか（セッションのバックアップから開くときだけ使う。tabsets.json には保存しない）</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Protected { get; set; }
}

/// <summary>名前付きのタブの組み合わせ。タブの並び順は Items の順</summary>
public class TabSet
{
    public string Name { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.Now;
    public List<SessionGroup> Groups { get; set; } = new();
    public List<TabSetItem> Items { get; set; } = new();

    /// <summary>使われていないグループを取り除いて、番号を詰め直す</summary>
    public void Compact()
    {
        var used = Items.Where(i => !i.Pinned && i.Group >= 0 && i.Group < Groups.Count).Select(i => i.Group).Distinct().OrderBy(x => x).ToList();
        var map = used.Select((g, n) => (g, n)).ToDictionary(x => x.g, x => x.n);
        foreach (var it in Items) it.Group = !it.Pinned && map.TryGetValue(it.Group, out var n) ? n : -1;
        Groups = used.Select(g => Groups[g]).ToList();
    }
}

/// <summary>タブセット（名前を付けて保存した、タブの組み合わせ）の保存先。tabsets.json に保存する</summary>
public static class TabSetStore
{
    public const int MaxSets = 100, MaxItems = 200;

    private static readonly string Path_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "tabsets.json");

    private static List<TabSet>? _sets;
    public static IReadOnlyList<TabSet> Sets => _sets ??= Load();

    // 書き込みは、JSON 化した複製をバックグラウンドで行う（画面を止めない）
    private static readonly DeferredJsonWriter<List<TabSet>> Writer = new(
        Path_, () => JsonSerializer.Deserialize<List<TabSet>>(JsonSerializer.Serialize(_sets ?? new())) ?? new(),
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));

    private static List<TabSet> Load()
    {
        try
        {
            if (File.Exists(Path_))
            {
                // 手で書き換えたファイルで、名前・タイトル・一覧などが null になっていても、読み込めるものは読み込む
                // （1つでも null があって例外になると、ファイル全体が「壊れている」扱いで退避されてしまうため）
                var list = JsonSerializer.Deserialize<List<TabSet>>(JsonFile.ReadAllText(Path_)) ?? new();
                var result = new List<TabSet>();
                foreach (var s in list)
                {
                    if (s == null) continue;
                    Normalize(s);
                    if (s.Name.Length > 0) result.Add(s);
                    if (result.Count >= MaxSets) break;
                }
                return result;
            }
        }
        catch (Exception ex)
        {
            // 壊れていたら、上書きされる前に退避する
            JsonFile.Quarantine(Path_, ex);
        }
        return new();
    }

    /// <summary>
    /// 読み込んだタブセットを、null や範囲外の値を含まない形に整える（Load と Import で共通）。
    ///  ・名前・タイトルが null → 空の文字列に。タイトルが長すぎれば 200 文字まで
    ///  ・Items / Groups が null → 空に。null の要素・開けないURL（Items）は取り除く
    ///  ・グループの名前が null → 空に。色が #RRGGBB の形でなければ、標準の青に
    ///  ・存在しないグループの番号は「無所属」に
    /// </summary>
    private static void Normalize(TabSet s)
    {
        s.Name ??= "";
        s.Groups = (s.Groups ?? new()).Where(g => g != null).Take(50).ToList();
        foreach (var g in s.Groups)
        {
            g.Name ??= "";
            if (g.Color is not { Length: 7 } c || c[0] != '#' || !c.Skip(1).All(Uri.IsHexDigit)) g.Color = "#3B82F6";
        }
        s.Items = (s.Items ?? new()).Where(i => i != null && IsSavable(i.Url)).Take(MaxItems).ToList();
        foreach (var i in s.Items)
        {
            i.Title = i.Title is { Length: > 200 } t ? t[..200] : (i.Title ?? "");
            if (i.Group < 0 || i.Group >= s.Groups.Count) i.Group = -1;
        }
    }

    /// <summary>タブセットに入れられるURL（http / https / file / ftp）</summary>
    public static bool IsSavable(string? url)
        => url is { Length: > 0 and <= 4096 }
           && Uri.TryCreate(url, UriKind.Absolute, out var u)
           && (u.Scheme is "http" or "https" or "file" or "ftp");

    public static TabSet? Find(string name)
        => Sets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>同じ名前があれば中身を置き換え（位置は変えない）、なければ末尾に作る。作れなければ null</summary>
    public static TabSet? Upsert(string name, List<TabSetItem> items, List<SessionGroup> groups)
    {
        var set = Find(name);
        if (set == null)
        {
            if (Sets.Count >= MaxSets) return null;
            set = new TabSet { Name = name };
            ((List<TabSet>)Sets).Add(set);
        }
        set.Items = items.Take(MaxItems).ToList();
        set.Groups = groups;
        set.Updated = DateTime.Now;
        set.Compact();
        Save();
        return set;
    }

    /// <summary>ページを1つ追加する。すでに入っているURL（# 以降は無視）なら false</summary>
    public static bool AddPage(TabSet set, string url, string title)
    {
        static string Key(string u) { int i = u.IndexOf('#'); return (i < 0 ? u : u[..i]).TrimEnd('/'); }
        if (!IsSavable(url) || set.Items.Count >= MaxItems || set.Items.Any(i => Key(i.Url) == Key(url))) return false;
        set.Items.Add(new TabSetItem { Url = url, Title = title.Length > 200 ? title[..200] : title });
        set.Updated = DateTime.Now;
        Save();
        return true;
    }

    public static bool Rename(TabSet set, string newName)
    {
        var other = Find(newName);
        if (other != null && other != set) return false;
        set.Name = newName;
        Save();
        return true;
    }

    public static void Delete(TabSet set)
    {
        if (((List<TabSet>)Sets).Remove(set)) Save();
    }

    /// <summary>タブセットの中身を直接書き換えたあとに呼ぶ</summary>
    public static void Save()
    {
        _ = Sets;
        Writer.Now();
    }

    // ───────── エクスポート／インポート ─────────
    private const string FileFormat = "NetCompass.TabSets";
    private class TabSetFile
    {
        public string Format { get; set; } = "";
        public List<TabSet> Sets { get; set; } = new();
    }

    public static void Export(string path)
    {
        var opt = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        JsonFile.WriteAtomic(path, JsonSerializer.Serialize(new TabSetFile { Format = FileFormat, Sets = Sets.ToList() }, opt));   // 一時ファイル経由（失敗しても、元のファイルを壊さない）
    }

    /// <summary>書き出したファイルを読み込んで、いまのタブセットに足す（同じ名前は「名前 (2)」にする）。読み込めないファイルは null</summary>
    public static (int Added, int Renamed)? Import(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 10_000_000) return null;
            var file = JsonSerializer.Deserialize<TabSetFile>(File.ReadAllText(path));
            if (file == null || file.Format != FileFormat) return null;
            int added = 0, renamed = 0;
            // 1つのタブセットに名前などの null があっても、全体を読み込めないことにはしない（そのセットだけ飛ばす）
            foreach (var s in (file.Sets ?? new()).Where(x => x != null))
            {
                if (Sets.Count >= MaxSets) break;
                Normalize(s);
                var name = FavPath.CleanName(s.Name);
                if (name.Length > 60) name = name[..60];
                var items = s.Items;
                if (name.Length == 0 || items.Count == 0) continue;
                var unique = name;
                for (int n = 2; Find(unique) != null; n++) unique = $"{name} ({n})";
                if (unique != name) renamed++;
                var set = new TabSet { Name = unique, Updated = s.Updated, Groups = s.Groups, Items = items };
                set.Compact();
                ((List<TabSet>)Sets).Add(set);
                added++;
            }
            if (added > 0) Save();
            return (added, renamed);
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("TabSetStore.static", ignoredEx1); return null; }
    }

    public static void Flush() => Writer.Flush();
}
