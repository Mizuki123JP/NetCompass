using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>バックアップ1件の情報（メニューに並べる用）</summary>
public sealed record SessionBackupInfo(string Path, DateTime Time, string Kind, int Tabs, List<string> Titles, string? Name = null)
{
    public bool IsNamed => Name != null;
}

/// <summary>
/// タブの状態（session.json と同じ中身）の世代バックアップ。%LocalAppData%\NetCompass\session-backups\ に保存する。
/// 種類は3つ（古いものから自動で消す）:
///  ・start-（起動時）: 起動した直後に、前回終了時のタブの状態を残す（前回のタブを復元しない設定でも、あとから戻せる）
///  ・auto-（自動）   : 使っている間、10分ごとに残す（タブの URL・グループ・ピン留め・保護が前回のバックアップと同じなら残さない）
///  ・pre-（操作前）  : 「他のタブを閉じる」などでタブを一気に閉じる前と、バックアップから入れ替えて開く前に残す
/// これとは別に、名前付き（named-）: ユーザーが「旅行計画」などの名前を付けて残したもの。自動では消さず、件数の上限にも数えない。
/// 名前は、同じ名前のファイル「named-日時.name」に UTF-8 で保存する（バックアップの中身は session.json と同じ形のまま）。
/// 書き込みはバックグラウンドで行うので、画面は止まらない。Stealth ウィンドウのタブは対象外
/// </summary>
public static class SessionBackup
{
    public const string KindStart = "start", KindAuto = "auto", KindPre = "pre", KindNamed = "named";
    public const int MaxNameLength = 40;
    private const int KeepStart = 10, KeepAuto = 12, KeepPre = 10;
    private static readonly TimeSpan AutoInterval = TimeSpan.FromMinutes(10);
    private const string TimeFormat = "yyyyMMdd-HHmmss";

    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "session-backups");

    private static DispatcherTimer? _timer;
    private static Task _chain = Task.CompletedTask;   // 書き込みは順番に1つずつ（UIスレッドから呼ぶ）

    private static int Keep(string kind) => kind switch { KindStart => KeepStart, KindAuto => KeepAuto, _ => KeepPre };
    private static string Label(string kind) => kind switch { KindStart => "起動時", KindAuto => "自動", _ => "操作前" };

    /// <summary>起動時に、前回終了時のタブの状態（session.json の中身）を残す。タブが無いときは何もしない</summary>
    public static void BackupPrevious(SessionData? previous) => Snapshot(KindStart, previous);

    /// <summary>いまのタブの状態を、すぐに残す（タブを一気に閉じる前などに呼ぶ）</summary>
    public static void SnapshotNow(string kind = KindPre) => Snapshot(kind, SessionStore.Peek());

    /// <summary>使っている間の自動バックアップを始める（アプリで1回だけ）</summary>
    public static void StartAuto()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = AutoInterval };
        _timer.Tick += (_, _) => Snapshot(KindAuto, SessionStore.Peek());
        _timer.Start();
    }

    /// <summary>書き込み中のものがあれば、少しだけ待つ（アプリ終了時用）</summary>
    public static void Flush()
    {
        try { _chain.Wait(ExitFlush.Remaining(TimeSpan.FromSeconds(2))); } catch (Exception ignoredEx1) { Program.LogIgnored("SessionBackup.Flush", ignoredEx1); }
    }

    private static void Snapshot(string kind, SessionData? data)
    {
        if (data == null || data.Urls.Count == 0) return;
        string json;
        try { json = JsonSerializer.Serialize(data); }   // 保存する内容は、ここ（UIスレッド）で確定させる
        catch (Exception ignoredEx2) { Program.LogIgnored("SessionBackup.Snapshot", ignoredEx2); return; }
        var key = StateKey(data);
        _chain = _chain.ContinueWith(_ => Write(kind, json, key), TaskScheduler.Default);
    }

    /// <summary>
    /// 「前回のバックアップと同じ状態か」を見分けるための目印。
    /// URL の並びだけでなく、グループ（名前・色・どのタブがどれに入っているか）・ピン留め・保護も含める
    /// （これらだけを変えたときも、新しいバックアップを残すため）。
    /// 選んでいるタブ・タイトル・グループの折りたたみは、頻繁に変わるので含めない
    /// </summary>
    private static string StateKey(SessionData d)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var u in d.Urls) sb.Append(u).Append('\n');
        sb.Append('\u0001');
        foreach (var g in d.Groups) sb.Append(g.Name).Append('\u0002').Append(g.Color).Append('\n');
        sb.Append('\u0001').Append(string.Join(",", d.TabGroups));
        sb.Append('\u0001').Append(string.Join(",", d.Pinned.Distinct().OrderBy(i => i)));
        sb.Append('\u0001').Append(string.Join(",", d.Protected.Distinct().OrderBy(i => i)));
        return sb.ToString();
    }

    /// <summary>一時ファイルへ書いて、ディスクまで書き終える（JsonFile.WriteAtomic と同じ。名前の付け方が違うので、移すところは呼び出し側）。失敗したら一時ファイルを消して例外を投げる</summary>
    private static void WriteTempFile(string tmp, string text)
    {
        try
        {
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
            using var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception ex) { Program.LogIgnored("SessionBackup.WriteTempFile", ex); }
            throw;
        }
    }

    /// <summary>異常終了などで残った一時ファイルのうち、1日以上たったものを消す（書き込み中の新しいものは消さない）</summary>
    private static void CleanStaleTemp()
    {
        try
        {
            var limit = DateTime.UtcNow.AddDays(-1);
            foreach (var f in Directory.GetFiles(Dir, "*.json.tmp"))
                try { if (File.GetLastWriteTimeUtc(f) < limit) File.Delete(f); }
                catch (Exception ex) { Program.LogIgnored("SessionBackup.CleanStaleTemp", ex); }
        }
        catch (Exception ex) { Program.LogIgnored("SessionBackup.CleanStaleTemp", ex); }
    }

    private static void Write(string kind, string json, string key)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var existing = Files(kind);
            if (existing.Count > 0)
            {
                var newest = existing[0];
                // 直前の同じ種類のバックアップと、タブ（URL・グループ・ピン留め・保護）が同じなら、増やさない
                try
                {
                    var old = JsonSerializer.Deserialize<SessionData>(File.ReadAllText(newest.Path));
                    if (old != null && StateKey(old) == key) return;
                }
                catch (Exception ignoredEx3) { Program.LogIgnored("SessionBackup.Write", ignoredEx3); }
            }

            // 名前は「種類-日時」。秒単位なので、同じ秒にもう1件あるときは「-01」「-02」…を付けて、上書きしない
            var stamp = DateTime.Now.ToString(TimeFormat);
            CleanStaleTemp();
            var tmp = Path.Combine(Dir, $"{kind}-{stamp}.{Guid.NewGuid().ToString("N")[..8]}.json.tmp");   // 別のウィンドウ（プロセス）と名前が重ならないようにする
            WriteTempFile(tmp, json);   // ディスクまで書き終えてから名前を付ける（失敗したら一時ファイルは消える）
            bool moved = false;
            for (int seq = 0; seq < 100 && !moved; seq++)
            {
                var path = Path.Combine(Dir, seq == 0 ? $"{kind}-{stamp}.json" : $"{kind}-{stamp}-{seq:00}.json");
                try { File.Move(tmp, path, overwrite: false); moved = true; }
                catch (IOException) when (File.Exists(path)) { }   // すでにある名前 → 次の番号で試す
            }
            if (!moved)
            {
                try { File.Delete(tmp); } catch (Exception ignoredEx4) { Program.LogIgnored("SessionBackup.Write", ignoredEx4); }
                return;
            }

            foreach (var f in Files(kind).Skip(Keep(kind)))
                try { File.Delete(f.Path); } catch (Exception ignoredEx5) { Program.LogIgnored("SessionBackup.Write", ignoredEx5); }
        }
        catch (Exception ignoredEx6) { Program.LogIgnored("SessionBackup.Write", ignoredEx6); }
    }

    /// <summary>
    /// ファイル名「種類-yyyyMMdd-HHmmss.json」または「種類-yyyyMMdd-HHmmss-NN.json」から、日時と同じ秒の中での番号を読み取る
    /// </summary>
    private static bool TryParseName(string file, string kind, out DateTime time, out int seq)
    {
        time = default; seq = 0;
        var name = Path.GetFileNameWithoutExtension(file);
        if (name.Length < kind.Length + 1 + TimeFormat.Length || !name.StartsWith(kind + "-", StringComparison.Ordinal)) return false;
        var stamp = name.Substring(kind.Length + 1);
        if (!DateTime.TryParseExact(stamp[..TimeFormat.Length], TimeFormat, null,
                System.Globalization.DateTimeStyles.None, out time)) return false;
        var rest = stamp[TimeFormat.Length..];
        if (rest.Length == 0) return true;
        return rest[0] == '-' && int.TryParse(rest[1..], System.Globalization.NumberStyles.None, null, out seq);
    }

    /// <summary>その種類のバックアップのファイル（新しい順。同じ秒のものは番号の大きい方が新しい）</summary>
    private static List<(string Path, DateTime Time)> Files(string kind)
    {
        try
        {
            var list = new List<(string Path, DateTime Time, int Seq)>();
            foreach (var f in Directory.GetFiles(Dir, kind + "-*.json"))
                if (TryParseName(f, kind, out var t, out var seq)) list.Add((f, t, seq));
            return list.OrderByDescending(x => x.Time).ThenByDescending(x => x.Seq)
                       .Select(x => (x.Path, x.Time)).ToList();
        }
        catch (Exception ignoredEx7) { Program.LogIgnored("SessionBackup.TryParseName", ignoredEx7); return new(); }
    }

    /// <summary>すべてのバックアップを、新しい順に返す（読めないものは除く）</summary>
    public static List<SessionBackupInfo> GetAll()
    {
        var list = new List<SessionBackupInfo>();
        foreach (var kind in new[] { KindStart, KindAuto, KindPre, KindNamed })
            foreach (var (f, time) in Files(kind))
            {
                string? name = null;
                if (kind == KindNamed && (name = ReadName(f)) == null) continue;   // 名前が読めないものは並べない（ファイルはそのまま残す）
                try
                {
                    var d = JsonSerializer.Deserialize<SessionData>(File.ReadAllText(f));
                    if (d == null || d.Urls.Count == 0) continue;
                    var titles = new List<string>();
                    for (int i = 0; i < d.Urls.Count && titles.Count < 10; i++)
                    {
                        var t = i < d.Titles.Count ? d.Titles[i] : "";
                        titles.Add(t.Length > 0 ? t : UrlHelper.ToDisplay(d.Urls[i]));
                    }
                    list.Add(new SessionBackupInfo(f, time, kind == KindNamed ? "名前付き" : Label(kind), d.Urls.Count, titles, name));
                }
                catch (Exception ignoredEx8) { Program.LogIgnored("SessionBackup.GetAll", ignoredEx8); }
            }
        return list.OrderByDescending(b => b.Time).ToList();
    }

    public static SessionData? Load(string path)
    {
        try { return JsonSerializer.Deserialize<SessionData>(File.ReadAllText(path)); }
        catch (Exception ignoredEx9) { Program.LogIgnored("SessionBackup.Load", ignoredEx9); return null; }
    }

    public static void Delete(string path)
    {
        try { File.Delete(path); } catch (Exception ignoredEx10) { Program.LogIgnored("SessionBackup.Delete", ignoredEx10); }
        try { if (File.Exists(NamePath(path))) File.Delete(NamePath(path)); } catch (Exception ex) { Program.LogIgnored("SessionBackup.Delete", ex); }
    }

    // ───────── 名前付きのバックアップ ─────────

    private static string NamePath(string jsonPath) => Path.ChangeExtension(jsonPath, ".name");

    /// <summary>名前を整える（前後の空白・改行・制御文字を除き、MaxNameLength 文字まで）</summary>
    public static string NormalizeName(string? name)
    {
        var t = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return t.Length > MaxNameLength ? t[..MaxNameLength].TrimEnd() : t;
    }

    private static string? ReadName(string jsonPath)
    {
        try
        {
            var p = NamePath(jsonPath);
            if (!File.Exists(p)) return null;
            var n = NormalizeName(File.ReadAllText(p, System.Text.Encoding.UTF8));
            return n.Length > 0 ? n : null;
        }
        catch (Exception ex) { Program.LogIgnored("SessionBackup.ReadName", ex); return null; }
    }

    /// <summary>同じ名前（大文字・小文字は区別しない）の名前付きバックアップを探す。無ければ null</summary>
    public static SessionBackupInfo? FindNamed(string name)
    {
        name = NormalizeName(name);
        return GetAll().FirstOrDefault(b => b.IsNamed && string.Equals(b.Name, name, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// タブの状態を、名前を付けて残す。自動のバックアップとは別に保存し、古いものから消す対象にもしない。
    /// replacePath を渡すと、保存できたあとでそのバックアップを消す（同じ名前の上書き用）。成功したら true
    /// </summary>
    public static Task<bool> SaveNamedAsync(string name, SessionData? data, string? replacePath = null)
    {
        name = NormalizeName(name);
        if (name.Length == 0 || data == null || data.Urls.Count == 0) return Task.FromResult(false);
        string json;
        try { json = JsonSerializer.Serialize(data); }
        catch (Exception ex) { Program.LogIgnored("SessionBackup.SaveNamedAsync", ex); return Task.FromResult(false); }
        var work = _chain.ContinueWith(_ => WriteNamed(name, json, replacePath), TaskScheduler.Default);
        _chain = work;
        return work;
    }

    /// <summary>既にあるバックアップ（自動のものも）を、名前を付けて残す。元のバックアップはそのまま</summary>
    public static Task<bool> SaveNamedFromAsync(string name, string sourcePath, string? replacePath = null)
        => SaveNamedAsync(name, Load(sourcePath), replacePath);

    private static bool WriteNamed(string name, string json, string? replacePath)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var stamp = DateTime.Now.ToString(TimeFormat);
            CleanStaleTemp();
            var tmp = Path.Combine(Dir, $"{KindNamed}-{stamp}.{Guid.NewGuid().ToString("N")[..8]}.json.tmp");
            WriteTempFile(tmp, json);
            string? saved = null;
            for (int seq = 0; seq < 100 && saved == null; seq++)
            {
                var path = Path.Combine(Dir, seq == 0 ? $"{KindNamed}-{stamp}.json" : $"{KindNamed}-{stamp}-{seq:00}.json");
                if (File.Exists(NamePath(path))) continue;
                try { File.Move(tmp, path, overwrite: false); saved = path; }
                catch (IOException) when (File.Exists(path)) { }
            }
            if (saved == null)
            {
                try { File.Delete(tmp); } catch (Exception ex) { Program.LogIgnored("SessionBackup.WriteNamed", ex); }
                return false;
            }
            try { JsonFile.WriteAtomic(NamePath(saved), name); }
            catch (Exception ex)
            {
                Program.LogIgnored("SessionBackup.WriteNamed", ex);
                try { File.Delete(saved); } catch (Exception ex2) { Program.LogIgnored("SessionBackup.WriteNamed", ex2); }
                return false;
            }
            if (replacePath != null && !string.Equals(replacePath, saved, StringComparison.OrdinalIgnoreCase)) Delete(replacePath);
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("SessionBackup.WriteNamed", ex); return false; }
    }

    /// <summary>名前付きのバックアップの名前を変える。成功したら true</summary>
    public static bool Rename(string jsonPath, string name)
    {
        name = NormalizeName(name);
        if (name.Length == 0 || !File.Exists(jsonPath)) return false;
        try { JsonFile.WriteAtomic(NamePath(jsonPath), name); return true; }
        catch (Exception ex) { Program.LogIgnored("SessionBackup.Rename", ex); return false; }
    }

    public static void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            Process.Start(new ProcessStartInfo(Dir) { UseShellExecute = true });
        }
        catch (Exception ignoredEx11) { Program.LogIgnored("SessionBackup.OpenFolder", ignoredEx11); }
    }
}
