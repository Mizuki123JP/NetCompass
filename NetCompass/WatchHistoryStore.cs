using System.IO;

namespace NetCompass;

/// <summary>ウォッチの履歴の1件分（その時点で取得できた値）。作ったあとは書き換えない</summary>
public class WatchHistoryEntry
{
    /// <summary>値を確認した時刻（Unix ミリ秒）</summary>
    public long Time { get; set; }
    public string Text { get; set; } = "";
}

/// <summary>1つのウォッチ分の履歴。Items は古い順（いちばん後ろが最新）</summary>
public class WatchHistoryRecord
{
    public string Id { get; set; } = "";
    public List<WatchHistoryEntry> Items { get; set; } = new();
}

/// <summary>
/// ウォッチの値の変更履歴を watchhistory.json に保存する（watch.json とは別。watch.json の形は変えない）。
///  ・1つのウォッチにつき最大 MaxEntries 件（初回の値も含む）。超えたら古いものから消す
///  ・直前の履歴と同じ値は追加しない（同じ値の二重登録を防ぐ）
///  ・保存は WatchStore と同じ DeferredJsonWriter（バックグラウンドで書き、終了時は Flush で完了を待つ）
/// すべて UI スレッドから呼ぶこと
/// </summary>
public static class WatchHistoryStore
{
    public const int MaxEntries = 100;

    private static readonly string Path_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "watchhistory.json");

    private static List<WatchHistoryRecord>? _data;
    private static List<WatchHistoryRecord> Data => _data ??= Load();

    private static readonly DeferredJsonWriter<List<WatchHistoryRecord>> Writer = new(
        Path_, () => Data.Select(r => new WatchHistoryRecord { Id = r.Id, Items = new List<WatchHistoryEntry>(r.Items) }).ToList(),
        TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));

    /// <summary>履歴が変わった（追加・削除など）。UI スレッドで呼ばれる</summary>
    public static event Action? Changed;

    private static List<WatchHistoryRecord> Load()
    {
        try
        {
            if (File.Exists(Path_))
            {
                var list = System.Text.Json.JsonSerializer.Deserialize<List<WatchHistoryRecord>>(JsonFile.ReadAllText(Path_)) ?? new();
                var result = new List<WatchHistoryRecord>();
                var seen = new HashSet<string>();
                foreach (var r in list)
                {
                    if (r == null || string.IsNullOrEmpty(r.Id) || !seen.Add(r.Id)) continue;
                    var items = (r.Items ?? new())
                        .Where(e => e != null)
                        .Select(e => new WatchHistoryEntry { Time = e.Time, Text = Limit(e.Text ?? "") })
                        .ToList();
                    if (items.Count == 0) continue;
                    if (items.Count > MaxEntries) items = items.GetRange(items.Count - MaxEntries, MaxEntries);   // 新しい側を残す
                    result.Add(new WatchHistoryRecord { Id = r.Id, Items = items });
                }
                return result;
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(Path_, ex); }
        return new();
    }

    private static string Limit(string s) => s.Length > WatchStore.MaxPageTextLength ? s.Substring(0, WatchStore.MaxPageTextLength) : s;   // ページ全体の値は長く覚えるので、履歴も同じ長さまで残す

    /// <summary>そのウォッチの履歴（古い順）。無ければ空。複製を返す</summary>
    public static List<WatchHistoryEntry> Get(string id) =>
        Data.FirstOrDefault(r => r.Id == id) is { } rec ? new List<WatchHistoryEntry>(rec.Items) : new();

    public static int Count(string id) => Data.FirstOrDefault(r => r.Id == id)?.Items.Count ?? 0;

    /// <summary>
    /// 履歴を1件追加する。直前の履歴と同じ値なら追加しない（false）。
    /// MaxEntries を超えたら、古いものから消して新しい MaxEntries 件を残す
    /// </summary>
    public static bool Record(string id, string text, long time)
    {
        if (string.IsNullOrEmpty(id)) return false;
        text = Limit(text ?? "");
        if (time <= 0) time = WatchStore.Now();
        var rec = Data.FirstOrDefault(r => r.Id == id);
        if (rec == null)
        {
            rec = new WatchHistoryRecord { Id = id };
            Data.Add(rec);
        }
        else if (rec.Items.Count > 0 && rec.Items[^1].Text == text) return false;
        rec.Items.Add(new WatchHistoryEntry { Time = time, Text = text });
        if (rec.Items.Count > MaxEntries) rec.Items.RemoveRange(0, rec.Items.Count - MaxEntries);
        Save();
        return true;
    }

    /// <summary>
    /// 履歴がまだ無い既存のウォッチ（履歴機能の前から登録されていたもの）に、保存済みの LastText と LastChecked を
    /// 「過去の基準値」として登録する。すでに履歴があれば何もしない。
    /// 確認の結果で LastText / LastChecked を上書きする前の、ウォッチの内容を渡すこと
    /// </summary>
    public static bool EnsureBaseline(WatchItem w)
    {
        if (!SeedCore(w)) return false;
        Save();
        return true;
    }

    private static bool SeedCore(WatchItem w)
    {
        if (w.LastText == null) return false;   // まだ一度も確認できていない＝基準にする値が無い
        var rec = Data.FirstOrDefault(r => r.Id == w.Id);
        if (rec != null && rec.Items.Count > 0) return false;
        if (rec == null)
        {
            rec = new WatchHistoryRecord { Id = w.Id };
            Data.Add(rec);
        }
        rec.Items.Add(new WatchHistoryEntry { Time = w.LastChecked > 0 ? w.LastChecked : WatchStore.Now(), Text = Limit(w.LastText) });
        return true;
    }

    /// <summary>
    /// ウォッチの一覧を読み込んだときに呼ぶ。
    ///  ・履歴がまだ無い既存のウォッチに、基準になる値を登録する
    ///  ・対応するウォッチが無い履歴（削除のあとの保存漏れなど）を整理する
    /// </summary>
    internal static void Reconcile(IReadOnlyCollection<WatchItem> watches)
    {
        var ids = watches.Select(w => w.Id).ToHashSet();
        bool changed = Data.RemoveAll(r => !ids.Contains(r.Id)) > 0;
        foreach (var w in watches) changed |= SeedCore(w);
        if (changed) Save();
    }

    /// <summary>そのウォッチの履歴を消す（ウォッチを削除したとき）</summary>
    public static void Remove(string id)
    {
        if (Data.RemoveAll(r => r.Id == id) > 0) Save();
    }

    /// <summary>すべての履歴を消す（すべてのウォッチを削除したとき）</summary>
    public static void Clear()
    {
        if (Data.Count == 0) return;
        Data.Clear();
        Save();
    }

    private static void Save()
    {
        Writer.Schedule();
        Changed?.Invoke();
    }

    public static void Flush() => Writer.Flush();
}
