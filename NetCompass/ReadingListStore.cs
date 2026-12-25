using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace NetCompass;

/// <param name="Title">ページのタイトル</param>
/// <param name="Url">ページのURL</param>
/// <param name="Added">登録した日時</param>
/// <param name="Read">既読か（false なら未読）</param>
public record ReadingItem(string Title, string Url, DateTime Added, bool Read = false);

/// <summary>Add の結果</summary>
public enum ReadingAddResult
{
    Added,      // 新しく追加した
    Exists,     // すでに未読で入っていた
    Requeued,   // 既読で入っていたので、未読に戻して先頭へ移した
    Invalid,    // 追加できないURL（http / https 以外）
}

/// <summary>
/// 「あとで読む」リスト（リーディングリスト）。お気に入りとは別に、readinglist.json へ保存する。
/// 新しく登録したものが先頭（新しい順）。同じページ（# 以降を除いた URL）は1件だけ持つ
/// </summary>
public class ReadingListStore
{
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "readinglist.json");

    private readonly DeferredJsonWriter<ReadingItem[]> _writer;

    public ObservableCollection<ReadingItem> Items { get; } = new();

    public ReadingListStore()
    {
        _writer = new DeferredJsonWriter<ReadingItem[]>(
            _path, () => Items.ToArray(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10));
        try
        {
            if (File.Exists(_path))
            {
                var list = JsonSerializer.Deserialize<List<ReadingItem>>(JsonFile.ReadAllText(_path));
                if (list != null)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var it in list)
                    {
                        // 手で編集されたり壊れたりしていても、読める分だけ読む
                        if (it == null || string.IsNullOrWhiteSpace(it.Url) || !IsSupported(it.Url)) continue;
                        if (!seen.Add(Key(it.Url))) continue;
                        Items.Add(it with { Title = string.IsNullOrWhiteSpace(it.Title) ? UrlHelper.ToDisplay(it.Url) : it.Title });
                    }
                }
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(_path, ex); }
    }

    /// <summary>あとで読む に入れられるURLか（http / https のみ。新しいタブ・エラー画面・file などは対象外）</summary>
    public static bool IsSupported(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    /// <summary>同じページかどうかを見るためのキー（# 以降は同じページの中の位置なので除く）</summary>
    private static string Key(string url)
    {
        int i = url.IndexOf('#');
        return i < 0 ? url : url.Substring(0, i);
    }

    private int IndexOf(string? url)
    {
        if (string.IsNullOrEmpty(url)) return -1;
        var k = Key(url);
        for (int i = 0; i < Items.Count; i++)
            if (string.Equals(Key(Items[i].Url), k, StringComparison.Ordinal)) return i;
        return -1;
    }

    public bool Contains(string? url) => IndexOf(url) >= 0;

    public ReadingItem? Find(string? url)
    {
        int i = IndexOf(url);
        return i < 0 ? null : Items[i];
    }

    /// <summary>登録する。すでにあるときは重ねず、既読だったものだけ未読に戻して先頭へ移す</summary>
    public ReadingAddResult Add(string? title, string? url)
    {
        if (!IsSupported(url)) return ReadingAddResult.Invalid;
        int idx = IndexOf(url);
        if (idx >= 0)
        {
            var old = Items[idx];
            if (!old.Read) return ReadingAddResult.Exists;
            Items.RemoveAt(idx);
            Items.Insert(0, old with { Read = false, Added = DateTime.Now });
            _writer.Schedule();
            return ReadingAddResult.Requeued;
        }
        Items.Insert(0, new ReadingItem(
            string.IsNullOrWhiteSpace(title) ? UrlHelper.ToDisplay(url!) : title.Trim(), url!, DateTime.Now));
        _writer.Schedule();
        return ReadingAddResult.Added;
    }

    public bool Remove(string? url)
    {
        int idx = IndexOf(url);
        if (idx < 0) return false;
        Items.RemoveAt(idx);
        _writer.Schedule();
        return true;
    }

    public void Remove(ReadingItem item) => Remove(item.Url);

    /// <summary>消した項目を、登録日時の順（新しい順）の位置へ戻す。同じページが登録し直されていたら何もしない</summary>
    public bool Restore(ReadingItem item)
    {
        if (Contains(item.Url)) return false;
        int i = 0;
        while (i < Items.Count && Items[i].Added > item.Added) i++;
        Items.Insert(i, item);
        _writer.Schedule();
        return true;
    }

    /// <summary>既読・未読を切り替える（順番はそのまま）</summary>
    public bool SetRead(string? url, bool read)
    {
        int idx = IndexOf(url);
        if (idx < 0 || Items[idx].Read == read) return false;
        Items[idx] = Items[idx] with { Read = read };
        _writer.Schedule();
        return true;
    }

    /// <summary>
    /// 登録したときにタイトルが取れなかった（URLのままの）ものは、そのページを開いたときに本物のタイトルへ直す
    /// </summary>
    public void RefreshTitle(string? url, string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        int idx = IndexOf(url);
        if (idx < 0) return;
        var cur = Items[idx];
        bool placeholder = cur.Title == cur.Url || cur.Title == UrlHelper.ToDisplay(cur.Url);
        if (!placeholder || cur.Title == title) return;
        Items[idx] = cur with { Title = title.Trim() };
        _writer.Schedule();
    }

    /// <summary>既読のものをすべて削除する。削除した件数を返す</summary>
    public int RemoveRead()
    {
        int n = 0;
        for (int i = Items.Count - 1; i >= 0; i--)
            if (Items[i].Read) { Items.RemoveAt(i); n++; }
        if (n > 0) _writer.Schedule();
        return n;
    }

    public int UnreadCount => Items.Count(x => !x.Read);

    /// <summary>溜まっている保存を書き終える（アプリ終了時に呼ぶ）</summary>
    public void Flush() => _writer.Flush();
}
