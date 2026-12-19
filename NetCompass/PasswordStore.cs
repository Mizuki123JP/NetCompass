using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NetCompass;

/// <summary>保存したログイン情報の1件（Origin は「https://example.com」のような、スキーム＋ホスト＋ポート）</summary>
public sealed class PasswordEntry
{
    public string Origin { get; set; } = "";
    public string User { get; set; } = "";
    public string Pass { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// NetCompass 独自のパスワード保管庫。Windows DPAPI（このWindowsユーザーだけが復号できる）で暗号化して、
/// settings.json とは別のファイル（passwords.key）に保存する。平文はファイルにもログにも残さず、
/// 読み取りは30秒だけ短くメモリに控え（期限が来たら消す）、書き換えは必ずファイルから読み直す。暗号化されていて他のパソコンでは使えないので、バックアップには入れない
/// </summary>
public static class PasswordStore
{
    private static readonly string PathName = Path.Combine(JsonFile.Dir, "passwords.key");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NetCompass.Passwords.v1");
    private static readonly object Gate = new();

    private sealed class Box
    {
        public List<PasswordEntry> Entries { get; set; } = new();
        public List<string> Never { get; set; } = new();   // 「このサイトでは保存しない」にしたサイト
    }

    /// <summary>
    /// 保管庫を読む。ok=false は「いまは読めなかった」ことを表し、そのときの Box は空。
    /// 変更する処理は、ok=false のときは書き込まない（空の内容で、元のファイルを上書きして全件失うのを防ぐため）。
    ///  ・ファイルが無い: 空で ok=true（初回）
    ///  ・他のプログラムが使用中などの IOException / UnauthorizedAccessException: 壊れてはいないので、ファイルは触らず ok=false
    ///  ・復号できない・JSON として読めない: ファイルを「passwords.key.bad-日時」へ退避してから空で ok=true
    ///    （退避しないと、次の保存で上書きされて、復号できる状態に戻っても取り戻せなくなる）
    /// </summary>
    private static Box Load(out bool ok)
    {
        ok = true;
        try
        {
            if (!File.Exists(PathName)) return new Box();
            var cipher = File.ReadAllBytes(PathName);
            var plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<Box>(Encoding.UTF8.GetString(plain)) ?? new Box(); }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Program.LogIgnored("PasswordStore.Load", ex);   // 一時的に読めないだけ。ファイルはそのまま残す
            ok = false;
            return new Box();
        }
        catch (Exception ex)   // CryptographicException・JsonException など（例外の内容に秘密は含まれない）
        {
            Program.LogIgnored("PasswordStore.Load", ex);
            // 退避できたときだけ、空で始めてよい。退避できないなら、上書きしないよう ok=false にする
            ok = JsonFile.Quarantine(PathName, ex);
            return new Box();
        }
    }

    // ───────── 読み取り用の短時間キャッシュ ─────────
    // ページの読み込みやログイン欄のたびに、ファイルの読み込みと DPAPI の復号をUIスレッドで行うと重くなるため、
    // 読むだけの処理は、短い間だけメモリに控えた内容を使う。
    //  ・ファイルの更新時刻・大きさが変わったとき、書き込みをしたとき、一定時間（CacheTtl）たったときは捨てて読み直す
    //  ・平文を長く持たないよう、期限が来たら中身を消す
    //  ・書き換える処理は、キャッシュを使わず、必ずファイルから読み直す
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);
    private static Box? _cache;
    private static DateTime _cacheAtUtc;
    private static DateTime _cacheStamp;
    private static long _cacheLen;

    private static System.Threading.Timer? _cacheTimer;

    /// <summary>期限（CacheTtl）が来たら、読み取りがなくても控えを消す（次の読み取りまで平文がメモリに残らないように）</summary>
    private static void ArmCacheTimer()
    {
        var due = CacheTtl + TimeSpan.FromMilliseconds(250);
        if (_cacheTimer == null)
            _cacheTimer = new System.Threading.Timer(_ =>
            {
                lock (Gate)
                {
                    if (_cache != null && DateTime.UtcNow - _cacheAtUtc >= CacheTtl) DropCache();
                }
            }, null, due, System.Threading.Timeout.InfiniteTimeSpan);
        else
            _cacheTimer.Change(due, System.Threading.Timeout.InfiniteTimeSpan);
    }

    private static void DropCache()
    {
        var c = _cache;
        _cache = null;
        if (c == null) return;
        foreach (var e in c.Entries) e.Pass = "";   // 控えていたパスワードの文字列を手放す
    }

    /// <summary>読むだけの処理用。返した Box は書き換えないこと（Entries の中身は、呼び出し側で複製して使う）</summary>
    private static Box LoadCached()
    {
        try
        {
            var fi = new FileInfo(PathName);
            if (!fi.Exists) { DropCache(); return new Box(); }
            if (_cache != null && DateTime.UtcNow - _cacheAtUtc < CacheTtl
                && fi.LastWriteTimeUtc == _cacheStamp && fi.Length == _cacheLen)
                return _cache;
            var b = Load(out var ok);
            DropCache();
            if (ok && File.Exists(PathName))
            {
                var fi2 = new FileInfo(PathName);
                _cache = b; _cacheAtUtc = DateTime.UtcNow; _cacheStamp = fi2.LastWriteTimeUtc; _cacheLen = fi2.Length;
                ArmCacheTimer();
            }
            return b;
        }
        catch (Exception ex) { Program.LogIgnored("PasswordStore.LoadCached", ex); DropCache(); return Load(); }
    }

    private static Box Load() => Load(out _);

    private static bool Save(Box b)
    {
        // 書き込み用に読み直した内容は、キャッシュとは別の物。書いたあとはキャッシュを捨てて、次の読み取りでファイルから読み直す
        DropCache();
        try
        {
            if (b.Entries.Count == 0 && b.Never.Count == 0) { if (File.Exists(PathName)) File.Delete(PathName); return true; }
            var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(b));
            try { JsonFile.WriteAtomic(PathName, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser)); }
            finally { Array.Clear(plain, 0, plain.Length); }
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("PasswordStore.Save", ex); return false; }
    }

    private static PasswordEntry Clone(PasswordEntry e)
        => new() { Origin = e.Origin, User = e.User, Pass = e.Pass, Updated = e.Updated };

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>そのサイトの保存済みログイン情報（新しく使ったものが先頭）</summary>
    public static List<PasswordEntry> Find(string origin)
    {
        lock (Gate) return LoadCached().Entries.Where(x => Same(x.Origin, origin)).OrderByDescending(x => x.Updated).Select(Clone).ToList();
    }

    /// <summary>すべての保存済みログイン情報（管理画面用）</summary>
    public static List<PasswordEntry> All()
    {
        lock (Gate) return LoadCached().Entries.OrderBy(x => x.Origin, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.User).Select(Clone).ToList();
    }

    /// <summary>同じサイト・同じユーザー名があれば上書き、なければ追加する</summary>
    public static bool Upsert(string origin, string user, string pass)
    {
        lock (Gate)
        {
            var b = Load(out var ok);
            if (!ok) return false;
            var e = b.Entries.FirstOrDefault(x => Same(x.Origin, origin) && x.User == user);
            if (e == null) b.Entries.Add(e = new PasswordEntry { Origin = origin, User = user });
            e.Pass = pass;
            e.Updated = DateTime.UtcNow;
            b.Never.RemoveAll(x => Same(x, origin));
            return Save(b);
        }
    }

    public static bool Remove(string origin, string user)
    {
        lock (Gate)
        {
            var b = Load(out var ok);
            if (!ok) return false;
            b.Entries.RemoveAll(x => Same(x.Origin, origin) && x.User == user);
            return Save(b);
        }
    }

    /// <summary>保存済みのパスワードを1件返す（無ければ null）</summary>
    public static string? GetPass(string origin, string user)
    {
        lock (Gate) return LoadCached().Entries.FirstOrDefault(x => Same(x.Origin, origin) && x.User == user)?.Pass;
    }

    /// <summary>1件を書き換える（サイトやユーザー名の変更も含む）。変更後と同じサイト・ユーザー名のものが別にあれば、それは上書きされる</summary>
    public static bool Update(string oldOrigin, string oldUser, string origin, string user, string pass)
    {
        lock (Gate)
        {
            var b = Load(out var ok);
            if (!ok) return false;
            b.Entries.RemoveAll(x => Same(x.Origin, oldOrigin) && x.User == oldUser);
            b.Entries.RemoveAll(x => Same(x.Origin, origin) && x.User == user);
            b.Entries.Add(new PasswordEntry { Origin = origin, User = user, Pass = pass, Updated = DateTime.UtcNow });
            b.Never.RemoveAll(x => Same(x, origin));
            return Save(b);
        }
    }

    /// <summary>入力された URL を「https://example.com」の形にそろえる。http/https 以外や、読めないものは null（スキームを省いたときは https とみなす）</summary>
    public static string? NormalizeOrigin(string? input)
    {
        var t = (input ?? "").Trim();
        if (t.Length == 0) return null;
        if (!t.Contains("://")) t = "https://" + t;
        if (!Uri.TryCreate(t, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrEmpty(u.Host)) return null;
        return u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    /// <summary>CSV形式で保管庫を取り込む。Chrome/Edge の url,username,password 列に対応。</summary>
    public static (int Imported, int Skipped) ImportCsv(string csv)
    {
        var rows = ParseCsv(csv.TrimStart('\uFEFF'));
        if (rows.Count == 0) return (0, 0);
        // 1行目の列名から url / username / password の列を探す（Chrome・Edge・Firefox の url,username,password のほか、
        // Bitwarden の login_uri,login_username,login_password などにも対応）。url の列名が見つからなければ、ヘッダー無しの「url,ユーザー名,パスワード」順とみなす
        int urlH = FindCol(rows[0], UrlNames), userH = FindCol(rows[0], UserNames), passH = FindCol(rows[0], PassNames);
        // 3つのうち1つでも列名が見つかれば、1行目は見出し。見出しなのに足りない列があるときは、データ行と取り違えずにエラーにする
        bool hasHeader = urlH >= 0 || userH >= 0 || passH >= 0;
        int urlCol = hasHeader ? urlH : 0;
        int userCol = hasHeader ? userH : 1;
        int passCol = hasHeader ? passH : 2;
        if (urlCol < 0 || userCol < 0 || passCol < 0) throw new FormatException("CSVに url / username / password 列がありません。");
        int imported = 0, skipped = 0;
        lock (Gate)
        {
            var b = Load(out var ok);
            if (!ok) throw new IOException("パスワード保管庫を読み込めませんでした。");
            foreach (var row in rows.Skip(hasHeader ? 1 : 0))
            {
                if (row.Count <= Math.Max(urlCol, Math.Max(userCol, passCol))) { skipped++; continue; }
                var origin = NormalizeOrigin(row[urlCol]);
                var user = CsvUnprotect(row[userCol]); var pass = row[passCol];
                if (origin == null || user.Length == 0 || pass.Length == 0) { skipped++; continue; }
                var e = b.Entries.FirstOrDefault(x => Same(x.Origin, origin) && x.User == user);
                if (e == null) b.Entries.Add(e = new PasswordEntry { Origin = origin, User = user });
                e.Pass = pass; e.Updated = DateTime.UtcNow;
                b.Never.RemoveAll(x => Same(x, origin)); imported++;
            }
            if (!Save(b)) throw new IOException("パスワードを保存できませんでした。");
        }
        return (imported, skipped);
    }

    private static readonly string[] UrlNames = { "url", "login_uri", "uri", "website", "web site", "origin", "hostname" };
    private static readonly string[] UserNames = { "username", "login_username", "user name", "user", "login" };
    private static readonly string[] PassNames = { "password", "login_password", "pass" };

    /// <summary>列名の候補（前にあるものほど優先）に合う列の番号。見つからなければ -1</summary>
    private static int FindCol(List<string> header, string[] names)
    {
        foreach (var n in names)
        {
            int i = header.FindIndex(x => x.Trim().Equals(n, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) return i;
        }
        return -1;
    }

    /// <summary>Chrome/Edge互換の url,username,password CSVを書き出す。</summary>
    public static string ExportCsv()
    {
        lock (Gate)
        {
            var b = Load(out var ok);
            if (!ok) throw new IOException("パスワード保管庫を読み込めませんでした。");
            var lines = new List<string> { "name,url,username,password" };
            foreach (var e in b.Entries.OrderBy(x => x.Origin, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.User))
                lines.Add(string.Join(",", Csv(""), Csv(CsvProtect(e.Origin)), Csv(CsvProtect(e.User)), Csv(e.Pass)));
            return string.Join("\r\n", lines);
        }
    }

    // 表計算ソフトで開いたときに数式として実行されないよう、= + - @ やタブ・改行で始まるサイト名・ユーザー名には先頭に ' を付けて書き出し、
    // 取り込むときに外す（' に続けて同じ文字で始まる元の値にも付けるので、取り込みで元に戻る）。
    // パスワードは、他のブラウザーへそのまま取り込めるよう、変更しない
    private static bool IsFormulaChar(char c) => c is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n';
    // 先頭の ' の並びのあとに数式の文字が続くときだけ、' を1つ足す／外す（' が何個あっても、書き出して取り込むと元に戻る）
    private static int LeadingQuotes(string v) { int k = 0; while (k < v.Length && v[k] == '\'') k++; return k; }
    private static string CsvProtect(string v)
    {
        int k = LeadingQuotes(v);
        return k < v.Length && IsFormulaChar(v[k]) ? "'" + v : v;
    }
    private static string CsvUnprotect(string v)
    {
        int k = LeadingQuotes(v);
        return k >= 1 && k < v.Length && IsFormulaChar(v[k]) ? v[1..] : v;
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private static List<List<string>> ParseCsv(string input)
    {
        var result = new List<List<string>>(); var row = new List<string>(); var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < input.Length && input[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false; else cell.Append(c);
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < input.Length && input[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear();
                if (row.Any(x => x.Length > 0)) result.Add(row);
                row = new List<string>();
            }
            else cell.Append(c);
        }
        if (quoted) throw new FormatException("CSVの引用符が正しく閉じられていません。");
        row.Add(cell.ToString()); if (row.Any(x => x.Length > 0)) result.Add(row);
        return result;
    }

    public static bool IsNever(string origin) { lock (Gate) return LoadCached().Never.Any(x => Same(x, origin)); }

    public static bool AddNever(string origin)
    {
        lock (Gate)
        {
            var b = Load(out var ok);
            if (!ok) return false;
            if (!b.Never.Any(x => Same(x, origin))) b.Never.Add(origin);
            return Save(b);
        }
    }

    public static List<string> NeverList() { lock (Gate) return LoadCached().Never.ToList(); }

    public static bool RemoveNever(string origin)
    {
        lock (Gate)
        {
            var b = Load(out var ok);
            if (!ok) return false;
            b.Never.RemoveAll(x => Same(x, origin));
            return Save(b);
        }
    }
}
