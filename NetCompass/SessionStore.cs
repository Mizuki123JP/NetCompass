using System.IO;
using System.Text.Json;

namespace NetCompass;

public class SessionGroup
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#3B82F6";
    public bool Collapsed { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public object? Ref { get; set; }
}

public class SessionData
{
    /// <summary>タブグループの一覧（古い session.json には無い）</summary>
    public List<SessionGroup> Groups { get; set; } = new();
    /// <summary>各タブの所属グループ（Urls と同じ順。Groups の番号、無所属は -1）</summary>
    public List<int> TabGroups { get; set; } = new();
    public List<string> Urls { get; set; } = new();
    public int Selected { get; set; }
    public List<int> Protected { get; set; } = new();
    /// <summary>ナビゲーションロックしたタブの番号（Urls と同じ順。古い session.json には無い）</summary>
    public List<int> NavLocked { get; set; } = new();
    /// <summary>ピン留めしたタブの番号（Urls と同じ順。古い session.json には無い）。復元の設定に関わらず、必ず復元する</summary>
    public List<int> Pinned { get; set; } = new();
    /// <summary>タブセットから開いたピン留めタブの、タブセット側のURL（キーは Urls の番号）。ページが移動しても、起動時に二重に開かないために使う</summary>
    public Dictionary<int, string> PinSources { get; set; } = new();
    /// <summary>各タブのタイトル（Urls と同じ順。休止状態で復元するときの表示に使う。古い session.json には無い）</summary>
    public List<string> Titles { get; set; } = new();
}

/// <summary>開いているタブの一覧を保存し、次回起動時に復元できるようにする</summary>
public static class SessionStore
{
    private static readonly string Path_ = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "session.json");

    // タブの切り替え・ページ移動のたびに呼ばれるので、保存は少し待ってまとめて行い、
    // 内容が前回と同じならファイルには書かない（書き込みはバックグラウンド）
    private static SessionData _latest = new();
    private static readonly DeferredJsonWriter<SessionData> Writer = new(
        Path_, () => _latest, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));

    public static SessionData? Load()
    {
        try
        {
            if (File.Exists(Path_))
                return JsonSerializer.Deserialize<SessionData>(JsonFile.ReadAllText(Path_));
        }
        catch (Exception ex) { JsonFile.Quarantine(Path_, ex); }
        return null;
    }

    /// <summary>保存を依頼する。immediate=true のときは、すぐに書き終える</summary>
    public static void Save(SessionData data, bool immediate = false)
    {
        _latest = data;   // data は渡したあとに変更しないこと（呼び出し側は毎回新しく作っている）
        if (immediate) Writer.Now();
        else Writer.Schedule();
    }

    /// <summary>直近に保存を依頼した内容（バックアップ用）。タブが無いときは null</summary>
    public static SessionData? Peek() => _latest.Urls.Count > 0 ? _latest : null;

    /// <summary>溜まっている保存を書き終える（アプリ終了時に呼ぶ）</summary>
    public static void Flush() => Writer.Flush();
}
