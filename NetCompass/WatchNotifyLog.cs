using System.IO;
using System.Text.Json;

namespace NetCompass;

/// <summary>ウォッチの通知1回分の記録（いつ・どのウォッチの何を・どこへ送って、結果はどうだったか）</summary>
public class WatchNotifyEntry
{
    public const string KindChanged = "changed", KindLost = "lost", KindError = "error";
    public const string Sending = "送信中", Sent = "送信済み", Interrupted = "未確認（終了により中断）";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>通知した時刻（Unix ミリ秒）</summary>
    public long Time { get; set; }
    public string WatchId { get; set; } = "";
    public string Label { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>changed（値が変わった）/ lost（監視している場所が見つからない）/ error（ページを読み込めない状態が続いている）</summary>
    public string Kind { get; set; } = KindChanged;
    /// <summary>通知に出した「前」「今」の抜粋（変わったところは WatchDiff.MarkStart / MarkEnd で囲まれている）</summary>
    public string Before { get; set; } = "";
    public string After { get; set; } = "";
    /// <summary>通知先ごとの状態。空は「その通知先は使わなかった」。画面の通知は「表示」。メール・Webhook は「送信中」「送信済み」「失敗: 理由」</summary>
    public string Toast { get; set; } = "";
    public string Email { get; set; } = "";
    public string Webhook { get; set; } = "";
    /// <summary>メール・Webhook に添付するスクリーンショットの状態。空は「添付しない設定だった」</summary>
    public string Screenshot { get; set; } = "";
    /// <summary>Webhook の種類（Discord / Slack。送ったときの設定）</summary>
    public string WebhookKind { get; set; } = "";
}

/// <summary>
/// ウォッチの通知の履歴を watchnotify.json に保存する（新しい MaxEntries 件まで。超えたら古いものから消す）。
/// 保存は他のストアと同じ DeferredJsonWriter。メール・Webhook の結果は、送り終えてから書き換える。
/// すべて UI スレッドから呼ぶこと
/// </summary>
public static class WatchNotifyLog
{
    public const int MaxEntries = 300;
    private const int MaxTextLength = 800;

    private static readonly string Path_ = Path.Combine(JsonFile.Dir, "watchnotify.json");

    private static List<WatchNotifyEntry>? _data;
    private static List<WatchNotifyEntry> Data => _data ??= Load();

    private static readonly DeferredJsonWriter<List<WatchNotifyEntry>> Writer = new(
        Path_, () => Data.Select(Clone).ToList(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));

    /// <summary>履歴が変わった（追加・結果の更新・削除）。UI スレッドで呼ばれる</summary>
    public static event Action? Changed;

    private static WatchNotifyEntry Clone(WatchNotifyEntry e) => new()
    {
        Id = e.Id, Time = e.Time, WatchId = e.WatchId, Label = e.Label, Url = e.Url, Kind = e.Kind,
        Before = e.Before, After = e.After, Toast = e.Toast, Email = e.Email, Webhook = e.Webhook, WebhookKind = e.WebhookKind,
    };

    private static string Cut(string? s) => string.IsNullOrEmpty(s) ? "" : s.Length > MaxTextLength ? s[..MaxTextLength] : s;

    private static List<WatchNotifyEntry> Load()
    {
        try
        {
            if (File.Exists(Path_))
            {
                var list = JsonSerializer.Deserialize<List<WatchNotifyEntry>>(JsonFile.ReadAllText(Path_)) ?? new();
                var result = new List<WatchNotifyEntry>();
                var seen = new HashSet<string>();
                foreach (var e in list)
                {
                    if (e == null || string.IsNullOrEmpty(e.Id) || !seen.Add(e.Id)) continue;
                    var c = Clone(e);
                    c.Before = Cut(c.Before); c.After = Cut(c.After);
                    // 送信中のまま終了したものは、結果が分からない
                    if (c.Email == WatchNotifyEntry.Sending) c.Email = WatchNotifyEntry.Interrupted;
                    if (c.Webhook == WatchNotifyEntry.Sending) c.Webhook = WatchNotifyEntry.Interrupted;
                    result.Add(c);
                }
                if (result.Count > MaxEntries) result = result.GetRange(result.Count - MaxEntries, MaxEntries);
                return result;   // 古い順
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(Path_, ex); }
        return new();
    }

    /// <summary>通知の履歴（新しい順）。複製を返す</summary>
    public static List<WatchNotifyEntry> All()
    {
        var list = Data.Select(Clone).ToList();
        list.Reverse();
        return list;
    }

    public static int Count => Data.Count;

    /// <summary>1件追加する（古い順の末尾）。MaxEntries を超えたら、古いものから消す</summary>
    public static void Add(WatchNotifyEntry entry)
    {
        entry.Before = Cut(entry.Before);
        entry.After = Cut(entry.After);
        Data.Add(entry);
        if (Data.Count > MaxEntries) Data.RemoveRange(0, Data.Count - MaxEntries);
        Save();
    }

    /// <summary>送信の結果などを書き換える。すでに消えていれば何もしない</summary>
    public static void Update(string id, Action<WatchNotifyEntry> edit)
    {
        var e = Data.FirstOrDefault(x => x.Id == id);
        if (e == null) return;
        edit(e);
        Save();
    }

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

    /// <summary>終了時用: 溜まっている保存を書き終えるまで待つ</summary>
    public static void Flush() => Writer.Flush();
}
