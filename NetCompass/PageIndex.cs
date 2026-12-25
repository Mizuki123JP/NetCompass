using System.IO;
using System.Text;
using System.Text.Json;

namespace NetCompass;

/// <summary>索引に入れたページ1件ぶん（本文は NFKC に揃え済み。空白は1つに詰めてある）</summary>
public sealed class PageIndexEntry
{
    public string Url { get; init; } = "";
    public string Title { get; init; } = "";
    public string TitleN { get; init; } = "";   // 検索用に揃えたタイトル（保存はしない）
    public string Text { get; init; } = "";
    public DateTime Time { get; init; }
}

/// <summary>検索で見つかった1件。Snippet は本文の一致した付近（本文に一致が無いときは空）</summary>
public sealed record PageSearchHit(PageIndexEntry Entry, string Snippet, int Score);

/// <summary>
/// 履歴の「本文検索」用の索引。開いたページの本文の先頭の一部を、この端末の中だけに保存する。
///  ・保存先: %LocalAppData%\NetCompass\pageindex.jsonl（1行1ページ。同じ URL は後の行が優先。削除は「del」の行）
///  ・追記はバックグラウンドで行い、画面を止めない。行が溜まりすぎたら、一時ファイル経由で書き直す（圧縮）
///  ・読み込みは最初に必要になったときに1回だけ。壊れた行（強制終了で途中までしか書けなかったものなど）は、その行だけ飛ばす
///  ・最大 MaxEntries ページ。超えたら古いものから消す。本文は MaxChars 文字まで
///  ・検索は、空白区切りの語をすべて含むページ（AND）。全角/半角・大文字小文字は区別しない
///  ・履歴を消すとき（HistoryStore.Clear / Remove）は、ここも一緒に消す。消した直後に、実行中の追記が復活させないよう世代を持つ
/// </summary>
public static class PageIndex
{
    public const int MaxEntries = 1500;
    public const int MaxChars = 4000;
    public const int MinChars = 80;

    private static readonly string FilePath = Path.Combine(JsonFile.Dir, "pageindex.jsonl");
    private static readonly object Gate = new();
    private static readonly Dictionary<string, PageIndexEntry> Items = new(StringComparer.Ordinal);
    private static bool _loaded;
    private static int _lines;    // ファイルの行数（圧縮するかどうかの判断に使う）
    private static int _gen;      // Clear するたびに増える
    private static int _purge;    // Clear・RemoveOrigin のたびに増える（消したものを戻さないため）

    private sealed class Line
    {
        public string? U { get; set; }
        public string? T { get; set; }
        public string? X { get; set; }
        public long D { get; set; }
        public bool Del { get; set; }
    }

    /// <summary>URL から索引のキーを作る（# 以降は除く）。対象外（http/https 以外）は空文字</summary>
    public static string KeyOf(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (!(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return "";
        int i = url.IndexOf('#');
        return i >= 0 ? url.Substring(0, i) : url;
    }

    /// <summary>保存済みの索引があるか（読み込まずに確かめる）</summary>
    public static bool HasData
    {
        get { lock (Gate) { if (Items.Count > 0) return true; } try { return File.Exists(FilePath) && new FileInfo(FilePath).Length > 0; } catch (IOException) { return false; } }
    }

    /// <summary>先に読み込んでおく（バックグラウンド）</summary>
    public static void WarmUp() => Task.Run(() => { try { lock (Gate) EnsureLoadedLocked(); } catch (Exception ex) { Program.LogIgnored("PageIndex.WarmUp", ex); } });

    // ───────── 追加・削除 ─────────

    /// <summary>ページの本文を索引に入れる（バックグラウンドで行う）。短すぎる本文・対象外の URL は入れない</summary>
    public static void Add(string? url, string? title, string? text)
    {
        var key = KeyOf(url);
        if (key.Length == 0 || string.IsNullOrWhiteSpace(text)) return;
        var t = text!.Trim();
        if (t.Length < MinChars) return;
        int gen = Volatile.Read(ref _gen);
        var time = DateTime.Now;
        var ttl = title ?? "";
        Task.Run(() =>
        {
            try { AddCore(gen, key, ttl, t, time); }
            catch (Exception ex) { Program.LogIgnored("PageIndex.Add", ex); }
        });
    }

    private static void AddCore(int gen, string key, string title, string text, DateTime time)
    {
        if (text.Length > MaxChars) text = text.Substring(0, MaxChars);
        text = Norm(text);
        if (text.Length > MaxChars) text = text.Substring(0, MaxChars);
        var entry = new PageIndexEntry { Url = key, Title = title, TitleN = Norm(title), Text = text, Time = time };
        lock (Gate)
        {
            if (gen != _gen) return;   // 追加を待つ間に、履歴が消された
            EnsureLoadedLocked();
            Items[key] = entry;
            if (Items.Count > MaxEntries + 50)
            {
                foreach (var old in Items.Values.OrderBy(e => e.Time).Take(Items.Count - MaxEntries).ToList()) Items.Remove(old.Url);
                CompactLocked();
                return;
            }
            AppendLocked(entry, del: false);
            if (_lines > Items.Count * 2 + 300) CompactLocked();
        }
    }

    /// <summary>1ページぶんを消す（履歴から消したとき）</summary>
    public static void Remove(string? url)
    {
        var key = KeyOf(url);
        if (key.Length == 0) return;
        try
        {
            lock (Gate)
            {
                EnsureLoadedLocked();
                if (Items.Remove(key)) AppendLocked(new PageIndexEntry { Url = key }, del: true);
            }
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.Remove", ex); }
    }

    /// <summary>「元に戻す」のために、消す前の1ページぶんを控える（無ければ null）</summary>
    public static (PageIndexEntry Entry, int Stamp)? Peek(string? url)
    {
        var key = KeyOf(url);
        if (key.Length == 0) return null;
        try
        {
            lock (Gate)
            {
                EnsureLoadedLocked();
                return Items.TryGetValue(key, out var e) ? (e, _purge) : null;
            }
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.Peek", ex); return null; }
    }

    /// <summary>控えた1ページぶんを戻す。控えたあとに、全削除やサイトごとの削除があったときは戻さない</summary>
    public static void Restore((PageIndexEntry Entry, int Stamp) saved)
    {
        try
        {
            lock (Gate)
            {
                if (saved.Stamp != _purge) return;
                EnsureLoadedLocked();
                if (Items.TryAdd(saved.Entry.Url, saved.Entry)) AppendLocked(saved.Entry, del: false);
            }
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.Restore", ex); }
    }

    /// <summary>あるサイト（オリジン）のページをすべて消す（サイトごとの設定で「索引しない」にしたとき）</summary>
    public static void RemoveOrigin(string? origin)
    {
        if (string.IsNullOrEmpty(origin)) return;
        try
        {
            lock (Gate)
            {
                _purge++;
                EnsureLoadedLocked();
                var gone = Items.Keys.Where(k => string.Equals(SiteStore.OriginOf(k), origin, StringComparison.OrdinalIgnoreCase)).ToList();
                if (gone.Count == 0) return;
                foreach (var k in gone) Items.Remove(k);
                CompactLocked();
            }
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.RemoveOrigin", ex); }
    }

    /// <summary>すべて消す（ファイルも消す）</summary>
    public static void Clear()
    {
        try
        {
            lock (Gate)
            {
                Interlocked.Increment(ref _gen);
                _purge++;
                Items.Clear();
                _loaded = true;
                _lines = 0;
                try { if (File.Exists(FilePath)) File.Delete(FilePath); }
                catch (Exception ex) { Program.LogIgnored("PageIndex.Clear", ex); }
            }
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.Clear", ex); }
    }

    // ───────── 検索 ─────────

    /// <summary>空白（全角も）で区切った語を、すべて含むページを探す。タイトル・URL・本文が対象。点数の高い順</summary>
    public static List<PageSearchHit> Search(string query, int max = 200)
    {
        var terms = Norm(query).Split(new[] { ' ', '　', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<PageSearchHit>();
        if (terms.Length == 0) return result;
        try
        {
            lock (Gate)
            {
                EnsureLoadedLocked();
                foreach (var e in Items.Values)
                {
                    int score = 0;
                    bool all = true;
                    foreach (var term in terms)
                    {
                        int s = 0;
                        if (e.TitleN.Contains(term, StringComparison.OrdinalIgnoreCase)) s += 5;
                        if (e.Url.Contains(term, StringComparison.OrdinalIgnoreCase)) s += 2;
                        s += Math.Min(CountOf(e.Text, term, 5), 5);
                        if (s == 0) { all = false; break; }
                        score += s;
                    }
                    if (!all) continue;
                    result.Add(new PageSearchHit(e, MakeSnippet(e.Text, terms), score));
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.Search", ex); }
        return result.OrderByDescending(h => h.Score).ThenByDescending(h => h.Entry.Time).Take(max).ToList();
    }

    private static int CountOf(string text, string term, int cap)
    {
        int n = 0, i = 0;
        while (n < cap && (i = text.IndexOf(term, i, StringComparison.OrdinalIgnoreCase)) >= 0) { n++; i += term.Length; }
        return n;
    }

    private static string MakeSnippet(string text, string[] terms)
    {
        foreach (var term in terms)
        {
            int idx = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            int start = Math.Max(0, idx - 30);
            int len = Math.Min(text.Length - start, 110);
            return (start > 0 ? "…" : "") + text.Substring(start, len) + (start + len < text.Length ? "…" : "");
        }
        return "";
    }

    /// <summary>全角/半角などの違いをならす（NFKC）。変換できない文字列はそのまま返す</summary>
    private static string Norm(string s)
    {
        try { return s.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return s; }
    }

    // ───────── ファイル ─────────

    private static void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        int lines = 0;
        bool needCompact = false;
        try
        {
            if (File.Exists(FilePath))
            {
                foreach (var raw in File.ReadLines(FilePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    lines++;
                    Line? l;
                    try { l = JsonSerializer.Deserialize<Line>(raw); }
                    catch (JsonException) { needCompact = true; continue; }   // 途中までしか書けなかった行など。その行だけ飛ばす
                    if (l?.U == null) { needCompact = true; continue; }
                    if (l.Del) { Items.Remove(l.U); continue; }
                    Items[l.U] = new PageIndexEntry
                    {
                        Url = l.U, Title = l.T ?? "", TitleN = Norm(l.T ?? ""), Text = l.X ?? "",
                        Time = new DateTime(Math.Clamp(l.D, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks)),
                    };
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.Load", ex); }
        _lines = lines;
        if (Items.Count > MaxEntries)
        {
            foreach (var old in Items.Values.OrderBy(e => e.Time).Take(Items.Count - MaxEntries).ToList()) Items.Remove(old.Url);
            needCompact = true;
        }
        if (needCompact || lines > Items.Count * 2 + 300) CompactLocked();
    }

    private static string ToLine(PageIndexEntry e, bool del)
        => JsonSerializer.Serialize(del
            ? new Line { U = e.Url, Del = true }
            : new Line { U = e.Url, T = e.Title, X = e.Text, D = e.Time.Ticks });

    private static void AppendLocked(PageIndexEntry e, bool del)
    {
        try
        {
            Directory.CreateDirectory(JsonFile.Dir);
            File.AppendAllText(FilePath, ToLine(e, del) + "\n", new UTF8Encoding(false));
            _lines++;
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.Append", ex); }
    }

    /// <summary>いまの内容で、ファイルを一時ファイル経由で書き直す（古い行・削除の行を無くす）</summary>
    private static void CompactLocked()
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var e in Items.Values.OrderBy(x => x.Time)) sb.Append(ToLine(e, false)).Append('\n');
            JsonFile.WriteAtomic(FilePath, new UTF8Encoding(false).GetBytes(sb.ToString()));
            _lines = Items.Count;
        }
        catch (Exception ex) { Program.LogIgnored("PageIndex.Compact", ex); }
    }
}
