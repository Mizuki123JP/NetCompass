using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NetCompass;

/// <param name="Folder">入っているフォルダー（"仕事" や "仕事/資料"）。最上位（リンクバー直下）は null</param>
public record Favorite(string Title, string Url, string? IconFile = null, string? Folder = null)
{
    /// <summary>お気に入りと一緒に保存した favicon（無ければ null）</summary>
    [JsonIgnore]
    public ImageSource? Icon => FavoritesStore.LoadIcon(IconFile);
}

/// <summary>リンクバーに出すフォルダー1つ分</summary>
public record FavoriteFolder(string FullPath, string Name);

/// <summary>フォルダーの場所を表す文字列（"A/B/C"）の扱い</summary>
public static class FavPath
{
    public const char Sep = '/';

    /// <summary>空白・余分な区切りを取り除く。最上位は null</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var parts = path.Split(Sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? null : string.Join(Sep, parts);
    }

    /// <summary>フォルダー名に使えない区切り文字を置き換える</summary>
    public static string CleanName(string? name) => (name ?? "").Replace(Sep, '／').Trim();

    public static string? Parent(string path)
    {
        int i = path.LastIndexOf(Sep);
        return i < 0 ? null : path.Substring(0, i);
    }

    public static string NameOf(string path)
    {
        int i = path.LastIndexOf(Sep);
        return i < 0 ? path : path.Substring(i + 1);
    }

    public static string Combine(string? parent, string name)
        => string.IsNullOrEmpty(parent) ? name : parent + Sep + name;

    /// <summary>path が folder そのもの、または folder の中（孫を含む）か</summary>
    public static bool IsSameOrUnder(string? path, string folder)
        => !string.IsNullOrEmpty(path)
           && (path == folder || path.StartsWith(folder + Sep, StringComparison.Ordinal));
}

/// <summary>favorites.json の中身（フォルダー対応後の形式。以前の「お気に入りだけの配列」も読める）</summary>
public class FavoritesFile
{
    public List<string> Folders { get; set; } = new();
    public List<Favorite> Items { get; set; } = new();
    /// <summary>最上位フォルダーのリンクバー上の位置（左にある最上位お気に入りの件数。無ければ先頭）</summary>
    public Dictionary<string, int> FolderSlots { get; set; } = new();
}

/// <summary>お気に入りをJSONファイルに保存・読み込みする</summary>
public class FavoritesStore
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "favorites.json");

    private readonly DeferredJsonWriter<FavoritesFile> _writer;

    /// <summary>すべてのお気に入り（フォルダーの中のものも含む）</summary>
    public ObservableCollection<Favorite> Items { get; } = new();

    /// <summary>フォルダーの一覧（"A"、"A/B" のように親を含めた場所。同じ階層の表示順は、この並び順）</summary>
    private readonly List<string> _folders = new();
    public IReadOnlyList<string> Folders => _folders;

    /// <summary>リンクバーに並べるもの（最上位のフォルダー → 最上位のお気に入り の順。FavoriteFolder か Favorite）</summary>
    public ObservableCollection<object> BarItems { get; } = new();

    public FavoritesStore()
    {
        _writer = new DeferredJsonWriter<FavoritesFile>(
            _path,
            () => new FavoritesFile { Folders = _folders.ToList(), Items = Items.ToList(), FolderSlots = new(_slots) },
            TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5));

        try
        {
            if (File.Exists(_path))
            {
                var text = JsonFile.ReadAllText(_path);
                List<Favorite>? list;
                List<string>? folders = null;
                if (text.TrimStart().StartsWith('['))
                {
                    list = JsonSerializer.Deserialize<List<Favorite>>(text);   // 以前の形式
                }
                else
                {
                    var file = JsonSerializer.Deserialize<FavoritesFile>(text);
                    list = file?.Items;
                    folders = file?.Folders;
                    if (file?.FolderSlots != null)
                        foreach (var kv in file.FolderSlots) _slots[kv.Key] = kv.Value;
                }
                if (folders != null) foreach (var fo in folders) EnsureFolder(FavPath.Normalize(fo));
                if (list != null)
                {
                    foreach (var f in list)
                    {
                        var folder = FavPath.Normalize(f.Folder);
                        EnsureFolder(folder);
                        Items.Add(folder == f.Folder ? f : f with { Folder = folder });
                    }
                }
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(_path, ex); }

        if (Items.Count == 0 && _folders.Count == 0)
        {
            Items.Add(new Favorite("Bing", "https://www.bing.com/"));
            Items.Add(new Favorite("@IT", "https://atmarkit.itmedia.co.jp/"));
            Items.Add(new Favorite("Wikipedia", "https://ja.wikipedia.org/"));
        }

        RebuildBar();
        Items.CollectionChanged += (_, _) => RebuildBar();
    }

    private static string? Norm(string? folder) => string.IsNullOrEmpty(folder) ? null : folder;

    // ───────── フォルダーの問い合わせ ─────────

    /// <summary>parent の直下にあるフォルダー（parent が null なら最上位）</summary>
    public IEnumerable<string> ChildFolders(string? parent) => _folders.Where(f => FavPath.Parent(f) == parent);

    /// <summary>folder の直下にあるお気に入り（folder が null なら最上位）</summary>
    public IEnumerable<Favorite> ItemsIn(string? folder) => Items.Where(i => Norm(i.Folder) == folder);

    /// <summary>folder の中（下の階層も含む）にあるお気に入り</summary>
    public IEnumerable<Favorite> ItemsUnder(string folder) => Items.Where(i => FavPath.IsSameOrUnder(i.Folder, folder));

    public int CountUnder(string folder) => ItemsUnder(folder).Count();

    // ───────── リンクバー用の並びを作る ─────────

    private bool _suspendBar;

    private readonly Dictionary<string, int> _slots = new();
    private List<string>? _prevTop;   // 前回並べた最上位お気に入りのURL（削除された分だけフォルダーを左へ詰める）

    private int SlotOf(string folder) => _slots.TryGetValue(folder, out var n) ? n : 0;

    private void RebuildBar()
    {
        if (_suspendBar) return;
        var items = ItemsIn(null).ToList();
        var urls = items.Select(x => x.Url).ToList();
        if (_prevTop != null)
        {
            var rest = urls.ToList();
            var removed = new List<int>();
            for (int i = 0; i < _prevTop.Count; i++)
                if (!rest.Remove(_prevTop[i])) removed.Add(i);
            // URLの編集（消えた数だけ増えた）は位置を変えない
            if (urls.Count < _prevTop.Count)
                foreach (var key in _slots.Keys.ToList())
                    _slots[key] -= removed.Count(i => i < _slots[key]);
        }
        _prevTop = urls;

        BarItems.Clear();
        var folders = ChildFolders(null).OrderBy(SlotOf).ToList();   // 同じ位置なら作った順
        int k = 0;
        for (int i = 0; i <= items.Count; i++)
        {
            while (k < folders.Count && (SlotOf(folders[k]) <= i || i == items.Count))
            {
                BarItems.Add(new FavoriteFolder(folders[k], FavPath.NameOf(folders[k])));
                k++;
            }
            if (i < items.Count) BarItems.Add(items[i]);
        }
    }

    /// <summary>リンクバー上で moving を target の前か後ろへ動かす（target が null ならいちばん右へ）</summary>
    public void MoveOnBar(object moving, object? target, bool after)
    {
        if (Equals(moving, target)) return;
        var list = BarItems.ToList();
        if (!list.Remove(moving)) return;
        int at = list.Count;
        if (target != null)
        {
            at = list.IndexOf(target);
            if (at < 0) return;
            if (after) at++;
        }
        list.Insert(at, moving);

        Batch(() =>
        {
            var order = list.OfType<Favorite>().ToList();
            var places = Enumerable.Range(0, Items.Count).Where(i => Norm(Items[i].Folder) == null).ToList();
            for (int n = 0; n < places.Count && n < order.Count; n++) Items[places[n]] = order[n];

            var names = list.OfType<FavoriteFolder>().Select(f => f.FullPath).ToList();
            var spots = Enumerable.Range(0, _folders.Count).Where(i => FavPath.Parent(_folders[i]) == null).ToList();
            for (int n = 0; n < spots.Count && n < names.Count; n++) _folders[spots[n]] = names[n];

            int left = 0;
            foreach (var entry in list)
                if (entry is FavoriteFolder fo) _slots[fo.FullPath] = left;
                else left++;
            _prevTop = order.Select(x => x.Url).ToList();
        });
    }

    /// <summary>まとめて変更するとき、リンクバーの作り直しを最後の1回にする</summary>
    private void Batch(Action change)
    {
        _suspendBar = true;
        try { change(); }
        finally { _suspendBar = false; }
        RebuildBar();
        Save();
    }

    // "A/B/C" を作るとき、足りない親（"A"、"A/B"）も作る
    private void EnsureFolder(string? path)
    {
        if (path == null) return;
        string cur = "";
        foreach (var part in path.Split(FavPath.Sep))
        {
            cur = cur.Length == 0 ? part : cur + FavPath.Sep + part;
            if (!_folders.Contains(cur)) _folders.Add(cur);
        }
    }

    // ───────── フォルダーの操作 ─────────

    /// <summary>フォルダーを作って場所を返す。名前が空・同じ名前があるときは null</summary>
    public string? AddFolder(string? parent, string name)
    {
        name = FavPath.CleanName(name);
        if (name.Length == 0) return null;
        var path = FavPath.Combine(FavPath.Normalize(parent), name);
        if (_folders.Contains(path)) return null;
        Batch(() => EnsureFolder(path));
        return path;
    }

    public bool RenameFolder(string path, string newName)
    {
        newName = FavPath.CleanName(newName);
        if (newName.Length == 0 || !_folders.Contains(path)) return false;
        return Relocate(path, FavPath.Combine(FavPath.Parent(path), newName));
    }

    /// <summary>フォルダーを別のフォルダーの中へ（newParent が null なら最上位へ）</summary>
    public bool MoveFolder(string path, string? newParent)
    {
        newParent = FavPath.Normalize(newParent);
        if (!_folders.Contains(path)) return false;
        if (newParent != null && !_folders.Contains(newParent)) return false;
        if (newParent != null && FavPath.IsSameOrUnder(newParent, path)) return false;   // 自分の中には移せない
        return Relocate(path, FavPath.Combine(newParent, FavPath.NameOf(path)));
    }

    // oldPath のフォルダーと、その中のフォルダー・お気に入りの場所を newPath に付け替える
    private bool Relocate(string oldPath, string newPath)
    {
        if (oldPath == newPath) return true;
        if (_folders.Contains(newPath)) return false;   // 同じ名前がすでにある
        Batch(() =>
        {
            for (int i = 0; i < _folders.Count; i++)
                if (FavPath.IsSameOrUnder(_folders[i], oldPath))
                    _folders[i] = newPath + _folders[i].Substring(oldPath.Length);
            if (_slots.Remove(oldPath, out var slot) && FavPath.Parent(newPath) == null) _slots[newPath] = slot;
            for (int i = 0; i < Items.Count; i++)
                if (FavPath.IsSameOrUnder(Items[i].Folder, oldPath))
                    Items[i] = Items[i] with { Folder = newPath + Items[i].Folder!.Substring(oldPath.Length) };
        });
        return true;
    }

    /// <summary>フォルダーと、その中のフォルダー・お気に入りをすべて削除する。消したお気に入りの件数を返す</summary>
    public int DeleteFolder(string path)
    {
        int removed = 0;
        var items = Items.Select((f, i) => (Index: i, Item: f)).Where(x => FavPath.IsSameOrUnder(x.Item.Folder, path)).ToList();
        var folders = _folders.Select((f, i) => (Index: i, Path: f)).Where(x => FavPath.IsSameOrUnder(x.Path, path)).ToList();
        if (items.Count > 0 || folders.Count > 0) _deleted.Push((items, folders, new(_slots)));
        Batch(() =>
        {
            for (int i = Items.Count - 1; i >= 0; i--)
                if (FavPath.IsSameOrUnder(Items[i].Folder, path)) { Items.RemoveAt(i); removed++; }
            _folders.RemoveAll(f => FavPath.IsSameOrUnder(f, path));
            _slots.Remove(path);
        });
        return removed;
    }

    /// <summary>同じ階層の中で1つ前（delta=-1）/ 後ろ（+1）へ</summary>
    public bool MoveFolderOrder(string path, int delta)
    {
        var parent = FavPath.Parent(path);
        var sib = ChildFolders(parent).ToList();
        int k = sib.IndexOf(path), t = k + delta;
        if (k < 0 || t < 0 || t >= sib.Count) return false;
        int a = _folders.IndexOf(path), b = _folders.IndexOf(sib[t]);
        Batch(() =>
        {
            (_folders[a], _folders[b]) = (_folders[b], _folders[a]);
            if (parent == null)
            {
                int sa = SlotOf(path), sb = SlotOf(sib[t]);
                _slots[path] = sb;
                _slots[sib[t]] = sa;
            }
        });
        return true;
    }

    // ───────── アイコン ─────────

    private static readonly string IconDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "favicons");

    /// <summary>保存してあるアイコン画像のパス（ポータルページで使う）</summary>
    public static string? IconPath(string? file)
        => string.IsNullOrEmpty(file) ? null : Path.Combine(IconDir, file);

    private static readonly Dictionary<string, ImageSource?> IconCache = new();

    public static ImageSource? LoadIcon(string? file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        if (IconCache.TryGetValue(file, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var path = Path.Combine(IconDir, file);
            if (File.Exists(path))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                img = bmp;
            }
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("FavoritesStore.LoadIcon", ignoredEx1); }
        IconCache[file] = img;
        return img;
    }

    /// <summary>favicon を PNG ファイルとして保存し、ファイル名を返す</summary>
    private static string? SaveIcon(string url, ImageSource? icon)
    {
        if (icon is not BitmapSource bmp) return null;
        try
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return SaveIconBytes(url, ms.ToArray());
        }
        catch (Exception ignoredEx2) { Program.LogIgnored("FavoritesStore.SaveIcon", ignoredEx2); return null; }
    }

    private static string? SaveIconBytes(string url, byte[] data)
    {
        try
        {
            Directory.CreateDirectory(IconDir);
            var name = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))) + ".png";
            JsonFile.WriteAtomic(Path.Combine(IconDir, name), data);
            IconCache.Remove(name);
            return name;
        }
        catch (Exception ignoredEx3) { Program.LogIgnored("FavoritesStore.SaveIconBytes", ignoredEx3); return null; }
    }

    // ───────── インポート / エクスポート ─────────

    /// <summary>エクスポート用：名前・URL・アイコン(PNG等のバイト列)・フォルダーの一覧</summary>
    public List<(string Title, string Url, byte[]? Icon, string? Folder)> Snapshot()
    {
        var list = new List<(string, string, byte[]?, string?)>();
        foreach (var f in Items)
        {
            byte[]? icon = null;
            try
            {
                if (!string.IsNullOrEmpty(f.IconFile))
                {
                    var p = Path.Combine(IconDir, f.IconFile);
                    if (File.Exists(p)) icon = File.ReadAllBytes(p);
                }
            }
            catch (Exception ignoredEx4) { Program.LogIgnored("FavoritesStore.SaveIconBytes", ignoredEx4); }
            list.Add((f.Title, f.Url, icon, Norm(f.Folder)));
        }
        return list;
    }

    /// <summary>
    /// インポート：同じフォルダーに登録済みのURLは飛ばし、追加した件数とスキップした件数を返す。
    /// folders には、空のフォルダーも含めて作りたいフォルダーを渡す
    /// </summary>
    public (int Added, int Skipped) ImportMany(
        IEnumerable<(string Title, string Url, byte[]? Icon, string? Folder)> items,
        IEnumerable<string>? folders = null)
    {
        int added = 0, skipped = 0;
        Batch(() =>
        {
            if (folders != null) foreach (var fo in folders) EnsureFolder(FavPath.Normalize(fo));
            foreach (var (title, url, icon, folder0) in items)
            {
                var folder = FavPath.Normalize(folder0);
                if (Items.Any(f => f.Url == url && Norm(f.Folder) == folder)) { skipped++; continue; }
                EnsureFolder(folder);
                var file = icon != null ? SaveIconBytes(url, icon) : null;
                Items.Add(new Favorite(string.IsNullOrWhiteSpace(title) ? url : title, url, file, folder));
                added++;
            }
        });
        return (added, skipped);
    }

    // ───────── お気に入りの操作 ─────────

    /// <summary>
    /// 追加する。folder が null（最上位）のときは、どこかに同じURLがあれば追加しない。
    /// フォルダーを指定したときは、そのフォルダーに同じURLがあれば追加しない。追加したら true
    /// </summary>
    public bool Add(string title, string url, ImageSource? icon = null, string? folder = null)
    {
        folder = FavPath.Normalize(folder);
        bool exists = folder == null
            ? Items.Any(f => f.Url == url)
            : Items.Any(f => f.Url == url && Norm(f.Folder) == folder);
        if (exists) return false;
        Batch(() =>
        {
            EnsureFolder(folder);
            Items.Add(new Favorite(string.IsNullOrWhiteSpace(title) ? url : title, url, SaveIcon(url, icon), folder));
        });
        return true;
    }

    /// <summary>アイコン未保存のお気に入りに、開いたページの favicon を補う</summary>
    public void SetIconIfMissing(string url, ImageSource icon)
    {
        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i].Url != url || !string.IsNullOrEmpty(Items[i].IconFile)) continue;
            var file = SaveIcon(url, icon);
            if (file != null) Replace(i, Items[i] with { IconFile = file });
        }
    }

    public void Replace(int index, Favorite f)
    {
        if (index < 0 || index >= Items.Count) return;
        Items[index] = f;
        Save();
    }

    /// <summary>
    /// 名前・URL・フォルダーの編集結果を反映して、反映後のお気に入りを返す。
    /// フォルダーが変わったときは、移動先フォルダーの末尾に置く
    /// </summary>
    public Favorite Update(Favorite old, Favorite updated)
    {
        int i = IndexOfRef(old);
        updated = updated with { Folder = FavPath.Normalize(updated.Folder) };
        if (i < 0) return updated;
        if (Norm(old.Folder) == updated.Folder)
        {
            Replace(i, updated);
        }
        else
        {
            Batch(() =>
            {
                EnsureFolder(updated.Folder);
                Items.RemoveAt(i);
                Items.Add(updated);
            });
        }
        return updated;
    }

    /// <summary>お気に入りを別のフォルダーの末尾へ（folder が null なら最上位へ）</summary>
    public void MoveToFolder(Favorite f, string? folder)
    {
        folder = FavPath.Normalize(folder);
        int i = IndexOfRef(f);
        if (i < 0 || Norm(f.Folder) == folder) return;
        Batch(() =>
        {
            EnsureFolder(folder);
            Items.RemoveAt(i);
            Items.Add(f with { Folder = folder });
        });
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= Items.Count) return;
        _deleted.Push((new() { (index, Items[index]) }, new(), new(_slots)));
        Items.RemoveAt(index);
        Save();
    }

    // 削除した分の控え（新しい順。NetCompass を終了するまで）
    private readonly Stack<(List<(int Index, Favorite Item)> Items, List<(int Index, string Path)> Folders, Dictionary<string, int> Slots)> _deleted = new();

    /// <summary>直前の削除を元の位置へ戻す。戻すものが無ければ false</summary>
    public bool UndoDelete()
    {
        if (_deleted.Count == 0) return false;
        var (items, folders, slots) = _deleted.Pop();
        Batch(() =>
        {
            foreach (var (index, path) in folders)
                if (!_folders.Contains(path)) _folders.Insert(Math.Min(index, _folders.Count), path);
            foreach (var (index, item) in items)
            {
                EnsureFolder(item.Folder);
                Items.Insert(Math.Min(index, Items.Count), item);
            }
            foreach (var kv in slots)
                if (_folders.Contains(kv.Key)) _slots[kv.Key] = kv.Value;
            _prevTop = null;
        });
        return true;
    }

    public void Move(int index, int delta)
    {
        int j = index + delta;
        if (index < 0 || index >= Items.Count || j < 0 || j >= Items.Count) return;
        Items.Move(index, j);
        Save();
    }

    /// <summary>同じフォルダーの中で1つ前（delta=-1）/ 後ろ（+1）へ</summary>
    public bool MoveItemOrder(Favorite f, int delta)
    {
        int i = IndexOfRef(f);
        if (i < 0) return false;
        var sib = ItemsIn(Norm(f.Folder)).ToList();
        int k = sib.FindIndex(x => ReferenceEquals(x, f)), t = k + delta;
        if (k < 0 || t < 0 || t >= sib.Count) return false;
        Items.Move(i, IndexOfRef(sib[t]));
        Save();
        return true;
    }

    /// <summary>参照で位置を探す（同じ内容のお気に入りがあっても取り違えない）</summary>
    public int IndexOfRef(Favorite f)
    {
        for (int i = 0; i < Items.Count; i++)
            if (ReferenceEquals(Items[i], f)) return i;
        return -1;
    }

    /// <summary>from の項目を to の位置へ移動する（ドラッグ並べ替え用）</summary>
    public void MoveTo(int from, int to)
    {
        if (from < 0 || from >= Items.Count || to < 0 || to >= Items.Count || from == to) return;
        Items.Move(from, to);
        Save();
    }

    /// <summary>保存を依頼する（少し待ってまとめて書く。終了時は FlushStores で書き終える）</summary>
    public void Save() => _writer.Schedule();

    /// <summary>溜まっている保存を書き終える（アプリ終了時に呼ぶ）</summary>
    public void Flush() => _writer.Flush();
}
