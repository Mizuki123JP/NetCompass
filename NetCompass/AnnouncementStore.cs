using System.IO;
using System.Text.Json;

namespace NetCompass;

/// <summary>公式から受信したお知らせと、端末内の既読状態。</summary>
public sealed class AnnouncementEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Category { get; set; } = "general";
    public string Severity { get; set; } = "normal";
    public string? Url { get; set; }
    public long CreatedAt { get; set; }
    public bool IsRead { get; set; }

    public AnnouncementEntry Clone() => new()
    {
        Id = Id,
        Title = Title,
        Body = Body,
        Category = Category,
        Severity = Severity,
        Url = Url,
        CreatedAt = CreatedAt,
        IsRead = IsRead,
    };
}

/// <summary>
/// 受信したお知らせを LocalAppData に保存する。
/// 既読状態は端末ごとに管理し、公式サーバーの削除通知が届いた場合はローカル一覧からも除く。
/// </summary>
public static class AnnouncementStore
{
    public const int MaxEntries = 1000;
    private static readonly string FilePath = Path.Combine(JsonFile.Dir, "announcements.json");
    private static readonly object Gate = new();
    private static StoreData? _data;

    private sealed class StoreData
    {
        public StoreData() { }
        public bool Initialized { get; set; }
        public List<AnnouncementEntry> Items { get; set; } = new();
    }

    public static event Action? Changed;

    private static StoreData Data
    {
        get
        {
            lock (Gate) return _data ??= Load();
        }
    }

    private static StoreData Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var data = JsonSerializer.Deserialize<StoreData>(JsonFile.ReadAllText(FilePath)) ?? new StoreData();
                data.Items ??= new();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                data.Items = data.Items
                    .Where(x => x != null && !string.IsNullOrWhiteSpace(x.Id) && seen.Add(x.Id))
                    .Select(Normalize)
                    .OrderBy(x => x.CreatedAt)
                    .TakeLast(MaxEntries)
                    .ToList();
                return data;
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(FilePath, ex); }
        return new StoreData();
    }

    private static AnnouncementEntry Normalize(AnnouncementEntry item)
    {
        item.Id = Cut(item.Id, 80);
        item.Title = Cut(item.Title, 120);
        item.Body = Cut(item.Body, 5000);
        item.Category = item.Category is "general" or "update" or "maintenance" or "development" or "security" ? item.Category : "general";
        item.Severity = item.Severity is "normal" or "important" or "critical" ? item.Severity : "normal";
        if (!IsHttpUrl(item.Url)) item.Url = null;
        return item;
    }

    private static string Cut(string? value, int max) => string.IsNullOrEmpty(value) ? "" : value.Length <= max ? value : value[..max];

    private static bool IsHttpUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && string.IsNullOrEmpty(uri.UserInfo);
    }

    public static List<AnnouncementEntry> All()
    {
        lock (Gate)
            return (_data ??= Load()).Items.OrderByDescending(x => x.CreatedAt).Select(x => x.Clone()).ToList();
    }

    public static int UnreadCount
    {
        get { lock (Gate) return (_data ??= Load()).Items.Count(x => !x.IsRead); }
    }

    /// <summary>初回の同期では起動前から存在したお知らせを既読として取り込み、以後に増えたものは未読にする。</summary>
    public static List<AnnouncementEntry> MergeFromServer(IEnumerable<AnnouncementEntry> remote, long syncStartedAt)
    {
        List<AnnouncementEntry> newlyUnread = new();
        bool changed = false;
        lock (Gate)
        {
            var data = _data ??= Load();
            bool firstSync = !data.Initialized;
            var remoteItems = remote.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Id)).ToList();
            var remoteIds = remoteItems.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var incoming in remoteItems)
            {
                if (incoming == null || string.IsNullOrWhiteSpace(incoming.Id)) continue;
                var normalized = Normalize(incoming.Clone());
                var existing = data.Items.FirstOrDefault(x => x.Id == normalized.Id);
                if (existing != null)
                {
                    existing.Title = normalized.Title;
                    existing.Body = normalized.Body;
                    existing.Category = normalized.Category;
                    existing.Severity = normalized.Severity;
                    existing.Url = normalized.Url;
                    existing.CreatedAt = normalized.CreatedAt;
                    continue;
                }

                normalized.IsRead = firstSync && normalized.CreatedAt <= syncStartedAt;
                data.Items.Add(normalized);
                changed = true;
                if (!normalized.IsRead) newlyUnread.Add(normalized.Clone());
            }

            // サーバーの最新100件と同期する。オフライン中に管理者が削除したお知らせも、次回同期で端末側から除く。
            // 100件そろっているときは、その範囲より古いものは削除されたと判断できないので残す
            long oldest = remoteItems.Count >= 100 ? remoteItems.Min(x => x.CreatedAt) : long.MinValue;
            var removed = data.Items.RemoveAll(x => x.CreatedAt <= syncStartedAt && x.CreatedAt > oldest && !remoteIds.Contains(x.Id));
            if (removed > 0) changed = true;

            data.Initialized = true;
            Trim(data);
            SaveLocked(data);
        }
        if (changed || newlyUnread.Count > 0) Changed?.Invoke();
        return newlyUnread;
    }

    /// <summary>WebSocket の新着イベント。すでに同期・受信済みなら重複通知しない。</summary>
    public static bool AddPush(AnnouncementEntry incoming)
    {
        if (incoming == null || string.IsNullOrWhiteSpace(incoming.Id)) return false;
        bool added;
        lock (Gate)
        {
            var data = _data ??= Load();
            if (data.Items.Any(x => x.Id == incoming.Id)) return false;
            var item = Normalize(incoming.Clone());
            item.IsRead = false;
            data.Items.Add(item);
            data.Initialized = true;
            Trim(data);
            SaveLocked(data);
            added = true;
        }
        if (added) Changed?.Invoke();
        return added;
    }

    public static void Remove(string id)
    {
        bool changed;
        lock (Gate)
        {
            var data = _data ??= Load();
            changed = data.Items.RemoveAll(x => x.Id == id) > 0;
            if (changed) SaveLocked(data);
        }
        if (changed) Changed?.Invoke();
    }

    public static void MarkRead(string id)
    {
        bool changed = false;
        lock (Gate)
        {
            var item = (_data ??= Load()).Items.FirstOrDefault(x => x.Id == id);
            if (item != null && !item.IsRead)
            {
                item.IsRead = true;
                SaveLocked(_data!);
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    public static void MarkAllRead()
    {
        bool changed = false;
        lock (Gate)
        {
            var data = _data ??= Load();
            foreach (var item in data.Items)
            {
                if (item.IsRead) continue;
                item.IsRead = true;
                changed = true;
            }
            if (changed) SaveLocked(data);
        }
        if (changed) Changed?.Invoke();
    }

    private static void Trim(StoreData data)
    {
        if (data.Items.Count > MaxEntries)
            data.Items = data.Items.OrderBy(x => x.CreatedAt).TakeLast(MaxEntries).ToList();
    }

    private static void SaveLocked(StoreData data)
    {
        try
        {
            JsonFile.WriteAtomic(FilePath, JsonSerializer.SerializeToUtf8Bytes(data));
        }
        catch (Exception ex) { Program.LogIgnored("AnnouncementStore.Save", ex); }
    }
}
