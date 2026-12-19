using System.IO;

namespace NetCompass;

/// <summary>ウォッチ（ページの一部を監視して、変わったら通知する）1件分の設定と、最後に見た値</summary>
public class WatchItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>監視するページのURL（http / https）</summary>
    public string Url { get; set; } = "";
    /// <summary>監視する要素の CSS セレクター</summary>
    public string Selector { get; set; } = "";
    /// <summary>一覧・通知に出す名前</summary>
    public string Label { get; set; } = "";
    /// <summary>確認の間隔（分）</summary>
    public int IntervalMinutes { get; set; } = 30;
    public bool Enabled { get; set; } = true;
    /// <summary>通知を一時停止する期限（Unix ミリ秒。0 はスヌーズなし。確認処理は止めない）</summary>
    public long SnoozeUntil { get; set; }
    /// <summary>通知する条件（WatchCondition の定数。空＝変化したら）</summary>
    public string Condition { get; set; } = "";
    /// <summary>条件の数値や言葉</summary>
    public string ConditionValue { get; set; } = "";
    /// <summary>範囲条件の上限値（ほかの条件では空）</summary>
    public string ConditionValue2 { get; set; } = "";
    /// <summary>最後に確認できた値（文字）。null は、まだ一度も確認できていない</summary>
    public string? LastText { get; set; }
    /// <summary>ひとつ前の値（通知に「前 → 今」と出すため）</summary>
    public string? PrevText { get; set; }
    public long LastChecked { get; set; }      // Unix ミリ秒（0 は未確認）
    public long LastChanged { get; set; }
    /// <summary>通知したあと、まだ一覧で見ていない変化がある</summary>
    public bool Unread { get; set; }
    /// <summary>要素が続けて見つからなかった回数（一時的な失敗で騒がないため）</summary>
    public int FailCount { get; set; }
    /// <summary>ページを読み込めなかった（通信エラー・タイムアウトなど）確認が、続けて何回あったか（ok や notfound で 0 に戻る）</summary>
    public int ErrorCount { get; set; }
    /// <summary>「場所が見つからない」を、今回の連続で通知済み（ok に戻ると false に戻る。小窓が見ていて通知を出せなかったときは立てない）</summary>
    public bool LostNotified { get; set; }
    /// <summary>「読み込めない」を、今回の連続で通知済み（読み込めると false に戻る）</summary>
    public bool ErrorNotified { get; set; }
    /// <summary>ok / notfound / error / （空＝未確認）</summary>
    public string Status { get; set; } = "";
    /// <summary>値の取り出し方の版（0＝以前の版。WatchStore.CurrentTextFormat と違うときは、次の確認で基準の値を取り直す）</summary>
    public int TextFormat { get; set; }
}

/// <summary>ウォッチの一覧を watch.json に保存する。Stealth のものは保存しない（そもそも追加できない）</summary>
public static class WatchStore
{
    public const int MaxItems = 50;
    /// <summary>値の取り出し方の版。2＝実際に画面に表示されている文字だけを取り出す（見えない部分を含めない）</summary>
    public const int CurrentTextFormat = 2;
    public const int MaxTextLength = 2000;
    /// <summary>「ページ全体をウォッチ」の値の最大の長さ。変わったところを通知に出せるよう、要素のウォッチより長く覚える（超えた分は、文字数とハッシュだけで変化を見分ける）</summary>
    public const int MaxPageTextLength = 20000;
    /// <summary>確認間隔の範囲（分）。1分きざみで指定できる</summary>
    public const int MinIntervalMinutes = 1;
    public const int MaxIntervalMinutes = 10080;
    /// <summary>「ページ全体をウォッチ」のときのセレクター（要素の選択では body は選べないので、ほかの項目と区別できる）</summary>
    public const string PageSelector = "body";
    public static bool IsPageSelector(string? selector) => selector == PageSelector;

    private static readonly string Path_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "watch.json");

    private static List<WatchItem>? _data;
    private static List<WatchItem> Data => _data ??= Load();

    private static readonly DeferredJsonWriter<List<WatchItem>> Writer = new(
        Path_, () => Data.Select(Clone).ToList(),
        TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));

    /// <summary>一覧が変わった（追加・削除・値の更新など）。UI スレッドで呼ばれる</summary>
    public static event Action? Changed;

    private static WatchItem Clone(WatchItem w) => new()
    {
        Id = w.Id, Url = w.Url, Selector = w.Selector, Label = w.Label, IntervalMinutes = w.IntervalMinutes,
        Enabled = w.Enabled, SnoozeUntil = w.SnoozeUntil, LastText = w.LastText, PrevText = w.PrevText, LastChecked = w.LastChecked,
        LastChanged = w.LastChanged, Unread = w.Unread, FailCount = w.FailCount, ErrorCount = w.ErrorCount, LostNotified = w.LostNotified, ErrorNotified = w.ErrorNotified, Status = w.Status, TextFormat = w.TextFormat,
        Condition = w.Condition ?? "", ConditionValue = w.ConditionValue ?? "", ConditionValue2 = w.ConditionValue2 ?? "",
    };

    private static List<WatchItem> Load()
    {
        try
        {
            if (File.Exists(Path_))
            {
                var list = System.Text.Json.JsonSerializer.Deserialize<List<WatchItem>>(JsonFile.ReadAllText(Path_)) ?? new();
                var items = list.Where(w => w != null && w.Id.Length > 0 && IsWatchableUrl(w.Url) && w.Selector.Length > 0).ToList();
                // 履歴機能の前から登録されていたウォッチに、いまの値を履歴の基準として登録する（履歴側の不具合で watch.json を退避しないよう、別に囲む）
                try { WatchHistoryStore.Reconcile(items); }
                catch (Exception ex) { Program.LogIgnored("WatchStore.Load", ex); }
                return items;
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(Path_, ex); }
        return new();
    }

    public static bool IsWatchableUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https");

    /// <summary>
    /// ページ内の見出しへのリンク（#section など）を除いたURL。
    /// ただし #/path や #!/path のような「ハッシュで画面を切り替えるサイト」の # 以降は、別のページを表すので残す
    /// </summary>
    public static string CleanUrl(string url)
    {
        var i = url.IndexOf('#');
        if (i < 0) return url;
        var frag = url.Substring(i);
        if (frag.StartsWith("#/", StringComparison.Ordinal) || frag.StartsWith("#!", StringComparison.Ordinal)) return url;
        return url.Substring(0, i);
    }

    public static int Count => Data.Count;
    public static List<WatchItem> All() => Data.Select(Clone).ToList();
    public static WatchItem? Get(string id) => Data.FirstOrDefault(w => w.Id == id) is { } w ? Clone(w) : null;

    /// <summary>追加する。上限・不正なURL・長すぎるセレクターのときは null</summary>
    public static WatchItem? Add(string url, string selector, string label, int intervalMinutes, string? baseline,
        string condition = "", string conditionValue = "", string conditionValue2 = "")
    {
        url = CleanUrl(url);
        if (!IsWatchableUrl(url) || selector.Length == 0 || selector.Length > 500 || Data.Count >= MaxItems) return null;
        var item = new WatchItem
        {
            Url = url,
            Selector = selector,
            Label = string.IsNullOrWhiteSpace(label) ? UrlHelper.ToDisplay(url) : label.Trim(),
            IntervalMinutes = ClampInterval(intervalMinutes),
            LastText = baseline == null ? null : Limit(baseline, selector),
            LastChecked = baseline == null ? 0 : Now(),
            Status = baseline == null ? "" : "ok",
            TextFormat = CurrentTextFormat,
            Condition = condition,
            ConditionValue = conditionValue,
            ConditionValue2 = conditionValue2,
        };
        Data.Add(item);
        if (baseline != null) WatchHistoryStore.Record(item.Id, item.LastText!, item.LastChecked);   // 初期値を、履歴の最初の1件にする
        Save();
        return Clone(item);
    }

    public static int ClampInterval(int minutes) => Math.Clamp(minutes, MinIntervalMinutes, MaxIntervalMinutes);
    /// <summary>値を、そのウォッチで覚える長さまでに切る（ページ全体のときだけ長い）</summary>
    public static string Limit(string s, string? selector = null)
    {
        int max = IsPageSelector(selector) ? MaxPageTextLength : MaxTextLength;
        return s.Length > max ? s.Substring(0, max) : s;
    }
    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>項目を書き換える（見つからなければ何もしない）。変更したら true</summary>
    public static bool Update(string id, Action<WatchItem> edit)
    {
        var w = Data.FirstOrDefault(x => x.Id == id);
        if (w == null) return false;
        edit(w);
        w.IntervalMinutes = ClampInterval(w.IntervalMinutes);
        if (w.Label.Length > 200) w.Label = w.Label.Substring(0, 200);
        Save();
        return true;
    }

    public static bool Remove(string id)
    {
        var n = Data.RemoveAll(w => w.Id == id);
        if (n == 0) return false;
        WatchHistoryStore.Remove(id);
        Save();
        return true;
    }

    public static void RemoveAll()
    {
        if (Data.Count == 0) return;
        Data.Clear();
        WatchHistoryStore.Clear();
        Save();
    }

    private static void Save()
    {
        Writer.Schedule();
        Changed?.Invoke();
    }

    public static void Flush() => Writer.Flush();
}
