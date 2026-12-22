using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace NetCompass;

public record HistoryEntry(string Title, string Url, DateTime Time);

/// <summary>閲覧履歴（新しい順）をJSONに保存する</summary>
public class HistoryStore
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "history.json");

    // ページを開くたびに最大3000件を毎回書き直さないよう、保存はまとめて・バックグラウンドで行う
    private readonly DeferredJsonWriter<HistoryEntry[]> _writer;

    public ObservableCollection<HistoryEntry> Items { get; } = new();

    public HistoryStore()
    {
        _writer = new DeferredJsonWriter<HistoryEntry[]>(
            _path, () => Items.ToArray(), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30));
        try
        {
            if (File.Exists(_path))
            {
                var list = JsonSerializer.Deserialize<List<HistoryEntry>>(JsonFile.ReadAllText(_path));
                if (list != null) foreach (var h in list) Items.Add(h);
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(_path, ex); }
    }

    public void Add(string? title, string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!(url.StartsWith("http://") || url.StartsWith("https://") || url.StartsWith("file:"))) return;

        if (Items.Count > 0 && Items[0].Url == url) Items.RemoveAt(0);
        Items.Insert(0, new HistoryEntry(
            string.IsNullOrWhiteSpace(title) ? UrlHelper.ToDisplay(url) : title, url, DateTime.Now));
        while (Items.Count > 3000) Items.RemoveAt(Items.Count - 1);
        _writer.Schedule();
    }

    public void Remove(HistoryEntry e) { Items.Remove(e); _writer.Schedule(); PageIndex.Remove(e.Url); }   // 本文の索引からも消す

    /// <summary>全削除はすぐ反映する（プライバシーのため、書き込みを待たせない）</summary>
    public void Clear()
    {
        Items.Clear(); _writer.Now();
        PageIndex.Clear();              // 本文の索引
        SiteIcons.Clear();              // 見たサイトのアイコン
        WebViewCleanup.RequestHistoryClear();  // WebView2 側の閲覧履歴
    }

    /// <summary>溜まっている保存を書き終える（アプリ終了時に呼ぶ）</summary>
    public void Flush() => _writer.Flush();
}
