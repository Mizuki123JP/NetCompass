using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace NetCompass;

/// <summary>バックアップに入れるデータの1つのまとまり（復元するときに、これを単位に選ぶ）</summary>
public sealed record BackupCategory(string Key, string Label, string[] Files, bool HasScripts = false);

/// <summary>読み込んで中身を確かめた、バックアップ ZIP の内容（まだ何も反映していない）</summary>
public sealed class BackupPreview
{
    public string AppVersion { get; set; } = "";
    public DateTime? Created { get; set; }
    /// <summary>復元できる項目（ZIP に入っていて、中身を確かめられたもの）</summary>
    public List<BackupCategory> Available { get; } = new();
    /// <summary>ZIP の中のファイル（キーは "data/settings.json" や "scripts/xxx.user.js"）</summary>
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Warnings { get; } = new();
}

/// <summary>書き出した結果</summary>
public sealed record BackupExportResult(int Files, int Scripts, List<string> Skipped);

/// <summary>
/// 設定・データの一括エクスポート／インポート。
///
/// 【エクスポート】 %LocalAppData%\NetCompass の JSON（設定・お気に入り・あとで読む・タブセット・ユーザースクリプト・ハイライト・メモ・
///   ウォッチ・非表示・サイトごとの設定）を、1つの ZIP にまとめる。ZIP は JsonFile.WriteAtomic で書く（書き込み中に失敗しても、元のファイルを壊さない）。
///   入れないもの: 閲覧履歴・セッション（開いているタブ）・ページタイトルの控え・Cookie・翻訳のAPIキー・メールのパスワード・Webhook の URL（DPAPI で暗号化されていて、このPCの
///   このユーザーでしか使えない）・@require のキャッシュ。壊れている JSON は ZIP に入れず、「書き出せなかったもの」として知らせる。
///
/// 【インポート】 動いているアプリのメモリ上のデータと、終了時の保存が、復元したファイルを上書きしてしまうので、動いている間はファイルを差し替えない。
///   ① ZIP を読み込み、中身を確かめる（形式・サイズ・ファイル名・JSON として読めるか）
///   ② 選んだ項目を import-pending フォルダーへ置く（最後に pending.json を書く。これが無いものは、途中で止まったものとして捨てる）
///   ③ アプリを再起動する。次の起動の、いちばん最初（各データを読み込む前）に、反映前の状態を backup-undo に ZIP で残してから、ファイルを差し替える
///   別の NetCompass が動いているときは反映しない（動いている側が、あとで上書きしてしまうため）。次に1つだけで起動したときに反映する。
/// </summary>
public static class DataBackup
{
    public const int FormatVersion = 1;

    private const string ManifestName = "manifest.json";
    private const string DataPrefix = "data/";
    private const string ScriptsPrefix = "scripts/";
    private const long MaxEntryBytes = 128L * 1024 * 1024;
    private const long MaxTotalBytes = 512L * 1024 * 1024;
    private const int MaxScripts = 1000;
    private const int KeepUndo = 3;

    /// <summary>ユーザースクリプトのコードを置くフォルダー（UserScripts.Dir と同じ場所。起動の最初に UserScripts を読み込まないよう、ここで組み立てる）</summary>
    private static string ScriptsDir => Path.Combine(JsonFile.Dir, "scripts");
    private static string PendingDir => Path.Combine(JsonFile.Dir, "import-pending");
    private static string UndoDir => Path.Combine(JsonFile.Dir, "backup-undo");

    public static readonly BackupCategory[] Categories =
    {
        new("settings", "設定", new[] { "settings.json" }),
        new("favorites", "お気に入り", new[] { "favorites.json" }),
        new("readinglist", "あとで読む", new[] { "readinglist.json" }),
        new("tabsets", "タブセット", new[] { "tabsets.json" }),
        new("userscripts", "ユーザースクリプト", new[] { "userscripts.json" }, HasScripts: true),
        new("highlights", "ページ内ハイライト", new[] { "highlights.json" }),
        new("memos", "メモ", new[] { "memos.json" }),
        new("watch", "ウォッチ（変更履歴・通知履歴を含む）", new[] { "watch.json", "watchhistory.json", "watchnotify.json" }),
        new("hidden", "非表示にした要素", new[] { "hidden.json" }),
        new("sites", "サイトごとの権限・設定", new[] { "sites.json" }),
    };

    // ───────── エクスポート ─────────

    /// <summary>
    /// バックアップ ZIP を書き出す。呼ぶ前に、各ストアの保存を済ませておくこと（ディスク上のファイルを読むため）。
    /// 書き出すものが何も無いときは、ファイルを作らず Files = 0 を返す
    /// </summary>
    public static BackupExportResult Export(string zipPath)
    {
        var bytes = BuildZip(out var files, out var scripts, out var skipped);
        if (files == 0 && scripts == 0) return new BackupExportResult(0, 0, skipped);
        JsonFile.WriteAtomic(zipPath, bytes);
        return new BackupExportResult(files, scripts, skipped);
    }

    private static byte[] BuildZip(out int files, out int scripts, out List<string> skipped)
    {
        skipped = new List<string>();
        files = 0; scripts = 0;
        var names = new List<string>();
        using var ms = new MemoryStream();
        using (var za = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var cat in Categories)
            {
                foreach (var f in cat.Files)
                {
                    var path = Path.Combine(JsonFile.Dir, f);
                    if (!File.Exists(path)) continue;
                    byte[] data;
                    try { data = ReadBytes(path); }
                    catch (Exception ex) { Program.LogIgnored("DataBackup.BuildZip", ex); skipped.Add(f); continue; }
                    if (data.LongLength > MaxEntryBytes || !IsValidJson(data)) { skipped.Add(f); continue; }   // 壊れたファイルを入れると、復元のとき ZIP ごと使えなくなる
                    AddEntry(za, DataPrefix + f, data);
                    names.Add(DataPrefix + f);
                    files++;
                }
                if (!cat.HasScripts || !Directory.Exists(ScriptsDir)) continue;
                foreach (var sp in Directory.GetFiles(ScriptsDir, "*.user.js").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(sp);
                    if (!IsSafeScriptName(name) || scripts >= MaxScripts) { skipped.Add("scripts/" + name); continue; }
                    byte[] data;
                    try { data = ReadBytes(sp); }
                    catch (Exception ex) { Program.LogIgnored("DataBackup.BuildZip", ex); skipped.Add("scripts/" + name); continue; }
                    if (data.LongLength > MaxEntryBytes) { skipped.Add("scripts/" + name); continue; }
                    AddEntry(za, ScriptsPrefix + name, data);
                    names.Add(ScriptsPrefix + name);
                    scripts++;
                }
            }

            var manifest = JsonSerializer.Serialize(new
            {
                app = "NetCompass",
                format = FormatVersion,
                appVersion = AboutWindow.AppVersion,
                created = DateTime.Now.ToString("o"),
                files = names,
            }, new JsonSerializerOptions { WriteIndented = true });
            AddEntry(za, ManifestName, Encoding.UTF8.GetBytes(manifest));
        }
        return ms.ToArray();
    }

    private static void AddEntry(ZipArchive za, string name, byte[] data)
    {
        var entry = za.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = DateTimeOffset.Now;
        using var s = entry.Open();
        s.Write(data, 0, data.Length);
    }

    /// <summary>ファイルを読む。他のプログラムが一時的に使っているときは、少し待って読み直す</summary>
    private static byte[] ReadBytes(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return File.ReadAllBytes(path); }
            catch (IOException) when (attempt < 3) { Thread.Sleep(100); }
        }
    }

    // ───────── インポート（読み込んで確かめる → 置いておく） ─────────

    /// <summary>
    /// バックアップ ZIP を読み込んで、中身を確かめる。使えないときは null（error に理由）。
    /// ZIP の中で受け付けるのは、manifest.json・data/ の決まったファイル名・scripts/ の安全な名前の .user.js だけ（ほかは無視する）
    /// </summary>
    public static BackupPreview? ReadZip(string path, out string error)
    {
        error = "";
        try
        {
            if (new FileInfo(path).Length > MaxTotalBytes) { error = "ファイルが大きすぎます。"; return null; }
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var za = new ZipArchive(fs, ZipArchiveMode.Read);

            var allowed = Categories.SelectMany(c => c.Files).ToDictionary(f => f, f => f, StringComparer.OrdinalIgnoreCase);
            var p = new BackupPreview();
            JsonDocument? manifest = null;
            long total = 0;
            int scripts = 0;
            try
            {
                foreach (var entry in za.Entries)
                {
                    var name = entry.FullName.Replace('\\', '/');
                    if (name.EndsWith('/') || entry.Length == 0 && name != ManifestName && !name.StartsWith(ScriptsPrefix)) continue;

                    string? key = null;
                    if (name == ManifestName) key = ManifestName;
                    else if (name.StartsWith(DataPrefix) && allowed.TryGetValue(name[DataPrefix.Length..], out var canon)) key = DataPrefix + canon;
                    else if (name.StartsWith(ScriptsPrefix))
                    {
                        var sn = name[ScriptsPrefix.Length..];
                        if (IsSafeScriptName(sn))
                        {
                            if (++scripts > MaxScripts) { if (scripts == MaxScripts + 1) p.Warnings.Add($"ユーザースクリプトが多すぎるため、{MaxScripts} 個までにしました"); continue; }
                            key = ScriptsPrefix + sn;
                        }
                    }
                    if (key == null) continue;   // 知らないファイルは無視する

                    if (entry.Length > MaxEntryBytes || (total += entry.Length) > MaxTotalBytes) { error = "ZIP の中のファイルが大きすぎます。"; return null; }
                    var data = ReadEntry(entry);
                    if (data == null) { error = "ZIP の中のファイルが大きすぎます。"; return null; }
                    if (key == ManifestName)
                    {
                        try { manifest = JsonDocument.Parse(StripBom(data)); }
                        catch (JsonException) { error = "NetCompass のバックアップとして読み込めませんでした（manifest.json が壊れています）。"; return null; }
                    }
                    else p.Files[key] = data;
                }

                if (manifest == null || manifest.RootElement.ValueKind != JsonValueKind.Object
                    || !manifest.RootElement.TryGetProperty("app", out var app) || app.ValueKind != JsonValueKind.String || app.GetString() != "NetCompass")
                { error = "NetCompass のバックアップではありません。"; return null; }
                if (manifest.RootElement.TryGetProperty("format", out var fmt) && fmt.ValueKind == JsonValueKind.Number
                    && fmt.TryGetInt32(out var formatNo) && formatNo > FormatVersion)
                { error = "新しいバージョンの NetCompass で作られたバックアップのため、読み込めません。NetCompass を新しくしてください。"; return null; }
                if (manifest.RootElement.TryGetProperty("appVersion", out var av) && av.ValueKind == JsonValueKind.String) p.AppVersion = av.GetString() ?? "";
                if (manifest.RootElement.TryGetProperty("created", out var cr) && cr.ValueKind == JsonValueKind.String
                    && DateTime.TryParse(cr.GetString(), out var created)) p.Created = created;
            }
            finally { manifest?.Dispose(); }

            // JSON として読めないファイルは、その項目ごと復元の対象から外す（壊れたデータで、いまのデータを置き換えないため）
            var broken = p.Files.Where(kv => kv.Key.StartsWith(DataPrefix) && !IsValidJson(kv.Value)).Select(kv => kv.Key).ToList();
            foreach (var key in broken)
            {
                p.Files.Remove(key);
                p.Warnings.Add($"{key[DataPrefix.Length..]} は壊れているため、復元の対象から外しました");
            }
            foreach (var cat in Categories)
            {
                bool brokenHere = cat.Files.Any(f => broken.Contains(DataPrefix + f, StringComparer.OrdinalIgnoreCase));
                bool has = cat.Files.Any(f => p.Files.ContainsKey(DataPrefix + f))
                           || (cat.HasScripts && p.Files.Keys.Any(k => k.StartsWith(ScriptsPrefix)));
                if (has && !brokenHere) p.Available.Add(cat);
            }
            if (p.Available.Count == 0) { error = "復元できるデータが入っていません。"; return null; }
            return p;
        }
        catch (InvalidDataException) { error = "ZIP ファイルとして読み込めませんでした。"; return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "ファイルを読み込めませんでした。\n" + ex.Message;
            return null;
        }
        catch (Exception ex)
        {
            Program.LogIgnored("DataBackup.ReadZip", ex);
            error = "バックアップを読み込めませんでした。\n" + ex.Message;
            return null;
        }
    }

    /// <summary>選んだ項目を import-pending フォルダーに置く（反映は次の起動時）。失敗したら、置きかけたものを消して例外を投げる</summary>
    public static void Stage(BackupPreview preview, IEnumerable<string> keys)
    {
        var selected = keys.ToHashSet();
        var dir = PendingDir;
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var info = new PendingInfo { Format = FormatVersion };
            foreach (var cat in preview.Available.Where(c => selected.Contains(c.Key)))
            {
                info.Keys.Add(cat.Key);
                foreach (var f in cat.Files)
                    if (preview.Files.TryGetValue(DataPrefix + f, out var data))
                        JsonFile.WriteAtomic(Path.Combine(dir, "data", f), data);
                if (!cat.HasScripts) continue;
                foreach (var kv in preview.Files.Where(k => k.Key.StartsWith(ScriptsPrefix)))
                    JsonFile.WriteAtomic(Path.Combine(dir, "scripts", kv.Key[ScriptsPrefix.Length..]), kv.Value);
            }
            if (info.Keys.Count == 0) { Directory.Delete(dir, true); return; }
            JsonFile.WriteAtomic(Path.Combine(dir, "pending.json"), JsonSerializer.Serialize(info));   // 最後に書く（これが無ければ、途中で止まったもの）
        }
        catch
        {
            TryDeleteDir(dir);
            throw;
        }
    }

    /// <summary>反映待ちの復元を取り消す</summary>
    public static void CancelPending() => TryDeleteDir(PendingDir);

    // ───────── 起動時の反映 ─────────

    private sealed class PendingInfo
    {
        public int Format { get; set; }
        public List<string> Keys { get; set; } = new();
        public int Attempts { get; set; }   // これまでに反映を試みた回数
        public bool UndoSaved { get; set; }     // 反映前の状態を残し終えたか（やり直しのときは作り直さない）
        public string? UndoPath { get; set; }   // 残したバックアップ（残すものが無かったときは null）
    }

    private static string? _applyResult;

    /// <summary>起動時に反映した結果のメッセージ（1回だけ取り出せる。何もしていなければ null）</summary>
    public static string? TakeApplyResult()
    {
        var r = _applyResult;
        _applyResult = null;
        return r;
    }

    /// <summary>
    /// 起動の最初（各ストアがファイルを読み込む前）に呼ぶ。再起動で渡された「前のプロセスの終了待ち」をしてから、
    /// 反映待ちの復元があれば、ファイルを差し替える。ここでの失敗は、アプリの起動を止めない
    /// </summary>
    public static bool PrepareStartup()
    {
        try { WaitForPreviousProcess(); } catch (Exception ex) { Program.LogIgnored("DataBackup.PrepareStartup", ex); }
        try { ApplyPending(); } catch (Exception ex) { Program.LogIgnored("DataBackup.PrepareStartup", ex); }
        return true;
    }

    /// <summary>再起動のとき、前のプロセスが終わる（保存を終えて、1プロセスだけの印を手放す）のを待つ（最長20秒）</summary>
    private static void WaitForPreviousProcess()
    {
        const string prefix = "--wait-pid=";
        foreach (var a in Environment.GetCommandLineArgs())
        {
            if (!a.StartsWith(prefix) || !int.TryParse(a[prefix.Length..], out var pid) || pid == Environment.ProcessId) continue;
            try { using var p = Process.GetProcessById(pid); p.WaitForExit(20000); }
            catch (ArgumentException) { /* すでに終了している */ }
            break;
        }
    }

    private static void ApplyPending()
    {
        var dir = PendingDir;
        if (!Directory.Exists(dir)) return;
        // 別の NetCompass が動いているときは反映しない（そちらが、あとで古い内容で上書きしてしまうため）。待ち状態のまま残す
        if (Mutex.TryOpenExisting(@"Local\NetCompass.SingleInstance", out var other)) { other.Dispose(); return; }

        var marker = Path.Combine(dir, "pending.json");
        PendingInfo? info = null;
        try { if (File.Exists(marker)) info = JsonSerializer.Deserialize<PendingInfo>(File.ReadAllText(marker)); }
        catch (Exception ex) { Program.LogIgnored("DataBackup.ApplyPending", ex); }
        if (info == null || info.Format > FormatVersion || info.Keys.Count == 0) { TryDeleteDir(dir); return; }   // 途中で止まったもの・読めないものは捨てる

        // 反映前の状態を残す。残せないときは、データを失わないように、復元をやめる
        // やり直しのときは、最初に残したものを使う（一部だけ反映された状態で作り直さない）
        string? undoPath;
        try
        {
            if (info.UndoSaved) undoPath = info.UndoPath;
            else
            {
                undoPath = WriteUndoBackup();
                info.UndoSaved = true;
                info.UndoPath = undoPath;
                // 反映の途中で終了しても作り直さないよう、すぐに控える
                try { JsonFile.WriteAtomic(marker, JsonSerializer.Serialize(info)); }
                catch (Exception ex) { Program.LogIgnored("DataBackup.ApplyPending.Undo", ex); }
            }
        }
        catch (Exception ex)
        {
            Program.LogIgnored("DataBackup.ApplyPending", ex);
            TryDeleteDir(dir);
            _applyResult = "データの復元は、反映前の状態を残せなかったため、中止しました（いまのデータはそのままです）。\n" + ex.Message;
            return;
        }

        // 設定を差し替える前に、保存済みの SMTP パスワードを、いまの送信先に結び付ける
        if (info.Keys.Contains("settings")) BindSmtpPassword();

        int applied = 0;
        var failed = new List<string>();
        var failedKeys = new List<string>();
        foreach (var cat in Categories.Where(c => info.Keys.Contains(c.Key)))
        {
            try
            {
                // 一覧（userscripts.json）より先にコードを置く（途中で失敗しても、一覧だけ新しくなって実ファイルが無い状態にしない）
                if (cat.HasScripts)
                {
                    WriteDisabledScriptList(dir);   // 先に全部オフの一覧を書く（途中で失敗しても、有効なまま中身が入れ替わらない）
                    applied += ApplyScripts(dir);
                }
                foreach (var f in cat.Files)
                {
                    if (f == "userscripts.json") continue;   // 上で書いた
                    var src = Path.Combine(dir, "data", f);
                    if (!File.Exists(src)) continue;   // バックアップに無かったファイルは、いまのものを残す
                    JsonFile.WriteAtomic(Path.Combine(JsonFile.Dir, f), File.ReadAllBytes(src));
                    applied++;
                    // 反映できたファイルは待ちから外す（同じ項目の別のファイルが失敗しても、次の起動で上書きし直さない）
                    try { File.Delete(src); } catch (Exception ex) { Program.LogIgnored("DataBackup.ApplyPending.Done", ex); }
                }
            }
            catch (Exception ex)
            {
                Program.LogIgnored("DataBackup.ApplyPending", ex);
                failed.Add(cat.Label);
                failedKeys.Add(cat.Key);
            }
        }
        // 失敗した項目があれば、その項目だけを反映待ちに残して、次の起動でやり直す（合わせて3回まで）。
        // 反映できた項目は外すので、そのあと変えた内容を上書きしない
        bool retry = false;
        bool userScripts = info.Keys.Contains("userscripts");
        if (failedKeys.Count > 0 && ++info.Attempts < 3)
        {
            try
            {
                info.Keys = failedKeys;
                JsonFile.WriteAtomic(marker, JsonSerializer.Serialize(info));
                retry = true;
            }
            catch (Exception ex) { Program.LogIgnored("DataBackup.ApplyPending.Retry", ex); }
        }
        if (!retry) TryDeleteDir(dir);

        var sb = new StringBuilder();
        sb.Append($"データの復元を反映しました（{applied} 個のファイル）。");
        if (userScripts) sb.Append("\n\nユーザースクリプトはすべてオフにしています。中身を確かめてから、必要なものだけオンにしてください。");
        if (failed.Count > 0) sb.Append("\n\n次の項目は反映できませんでした: " + string.Join("、", failed));
        if (retry) sb.Append("\n次に NetCompass を起動したとき、もう一度反映します。");
        if (undoPath != null) sb.Append("\n\n反映前の状態は、次のバックアップに残してあります（インポートで元に戻せます）。\n" + undoPath);
        _applyResult = sb.ToString();
    }

    private static void BindSmtpPassword()
    {
        var cfg = new SettingsData();
        try
        {
            var path = Path.Combine(JsonFile.Dir, "settings.json");
            if (File.Exists(path)) cfg = JsonSerializer.Deserialize<SettingsData>(StripBom(File.ReadAllBytes(path))) ?? cfg;
        }
        catch (Exception ex) { Program.LogIgnored("DataBackup.BindSmtpPassword", ex); }   // 読めなければ空の送信先に結び付く（入力し直しになる）
        WatchNotifySecret.BindLegacy(cfg);
    }

    private static List<UserScriptEntry> ParseScriptList(byte[]? data)
    {
        if (data == null) return new();
        try { return (JsonSerializer.Deserialize<List<UserScriptEntry>>(StripBom(data)) ?? new()).Where(e => e?.File != null).ToList(); }
        catch (JsonException ex) { Program.LogIgnored("DataBackup.ParseScriptList", ex); return new(); }
    }

    /// <summary>バックアップのスクリプトと、いまあるスクリプトを、すべてオフにした一覧を書く</summary>
    private static void WriteDisabledScriptList(string pendingDir)
    {
        var listFile = Path.Combine(pendingDir, "data", "userscripts.json");
        var list = ParseScriptList(File.Exists(listFile) ? File.ReadAllBytes(listFile) : null);
        var src = Path.Combine(pendingDir, "scripts");
        foreach (var dir in new[] { src, ScriptsDir })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.user.js"))
            {
                var name = Path.GetFileName(f);
                if (list.Any(e => string.Equals(e.File, name, StringComparison.OrdinalIgnoreCase))) continue;
                var patterns = MetaValues(File.ReadAllText(f), "match|include");
                list.Add(new UserScriptEntry { File = name, AllSites = patterns.Count == 0, Sites = string.Join("\n", patterns) });
            }
        }
        foreach (var e in list) e.Enabled = false;
        JsonFile.WriteAtomic(Path.Combine(JsonFile.Dir, "userscripts.json"), JsonSerializer.Serialize(list));
    }

    private static List<string> MetaValues(string code, string keys)
        => System.Text.RegularExpressions.Regex.Matches(code, @"^[ \t]*//[ \t]*@(?:" + keys + @")[ \t]+(.+?)[ \t\r]*$",
            System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();

    /// <summary>バックアップの設定のうち、通信先などを変えるもの（確認画面に値を出す）</summary>
    public static List<string> DescribeSettings(BackupPreview preview)
    {
        var res = new List<string>();
        if (!preview.Files.TryGetValue(DataPrefix + "settings.json", out var data)) return res;
        SettingsData? c;
        try { c = JsonSerializer.Deserialize<SettingsData>(StripBom(data)); }
        catch (JsonException ex) { Program.LogIgnored("DataBackup.DescribeSettings", ex); return new() { "・中身を確認できませんでした" }; }
        if (c == null) return res;
        var def = new SettingsData();
        void Add(string label, string? value, string? standard)
        {
            var v = (value ?? "").Trim();
            if (v.Length == 0 || v == (standard ?? "")) return;
            res.Add($"・{label}: {(v.Length > 120 ? v[..120] + "…" : v)}");
        }
        Add("プロキシ", c.ProxyServer, "");
        Add("ホームページ", c.HomeUrl, def.HomeUrl);
        Add("新しいタブのURL", c.NewTabUrl, def.NewTabUrl);
        Add("独自の検索URL", c.CustomSearchUrl, def.CustomSearchUrl);
        foreach (var k in KeywordSearch.Clean(c.SearchKeywords)) res.Add("・キーワード検索: " + k);
        Add("ダウンロード先", c.DownloadFolder, def.DownloadFolder);
        if (c.WatchEmailEnabled)
        {
            Add("通知メールのサーバー", $"{c.WatchEmailHost}:{c.WatchEmailPort}" + (c.WatchEmailSsl ? "" : "（暗号化なし）"), "");
            Add("通知メールの宛先", c.WatchEmailTo, "");
        }
        return res;
    }

    /// <summary>確認画面に出す「名前 — 適用先」の一覧</summary>
    public static List<string> DescribeScripts(BackupPreview preview)
    {
        var entries = ParseScriptList(preview.Files.GetValueOrDefault(DataPrefix + "userscripts.json"));
        return preview.Files.Where(kv => kv.Key.StartsWith(ScriptsPrefix)).Select(kv =>
        {
            var file = kv.Key[ScriptsPrefix.Length..];
            var code = Encoding.UTF8.GetString(StripBom(kv.Value));
            var entry = entries.FirstOrDefault(e => string.Equals(e.File, file, StringComparison.OrdinalIgnoreCase));
            var name = !string.IsNullOrWhiteSpace(entry?.Name) ? entry.Name : MetaValues(code, "name").FirstOrDefault() ?? file;
            var patterns = MetaValues(code, "match|include");
            var scope = entry != null ? (entry.AllSites ? "すべてのサイト" : (entry.Sites ?? "").Replace("\n", ", "))
                : patterns.Count == 0 ? "すべてのサイト" : string.Join(", ", patterns);
            return $"・{name} — {scope}";
        }).ToList();
    }

    /// <summary>
    /// ユーザースクリプトのコードを、バックアップのものに入れ替える。置いた数を返す。
    /// 先に新しいものをすべて読み込み、置いてから、バックアップに無い古い .user.js を消す
    /// （途中で失敗しても、いまのスクリプトを先に失うことがないように）
    /// </summary>
    private static int ApplyScripts(string pendingDir)
    {
        var src = Path.Combine(pendingDir, "scripts");
        var hasList = File.Exists(Path.Combine(pendingDir, "data", "userscripts.json"));
        if (!Directory.Exists(src) && !hasList) return 0;
        Directory.CreateDirectory(ScriptsDir);
        var fresh = new List<(string Name, byte[] Data)>();
        if (Directory.Exists(src))
            foreach (var f in Directory.GetFiles(src, "*.user.js"))
            {
                var name = Path.GetFileName(f);
                if (IsSafeScriptName(name)) fresh.Add((name, File.ReadAllBytes(f)));   // ここで読めなければ、何も変えずに失敗する
            }
        foreach (var (name, data) in fresh)
            JsonFile.WriteAtomic(Path.Combine(ScriptsDir, name), data);
        var keep = new HashSet<string>(fresh.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var old in Directory.GetFiles(ScriptsDir, "*.user.js"))
            if (!keep.Contains(Path.GetFileName(old)))
                try { File.Delete(old); } catch (Exception ex) { Program.LogIgnored("DataBackup.ApplyScripts", ex); }
        return fresh.Count;
    }

    /// <summary>いまのデータファイルを、反映前の状態として ZIP に残す（新しい3つまで）。残すものが無ければ null</summary>
    private static string? WriteUndoBackup()
    {
        var bytes = BuildZip(out var files, out var scripts, out _);
        if (files == 0 && scripts == 0) return null;
        var path = Path.Combine(UndoDir, $"before-import-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        JsonFile.WriteAtomic(path, bytes);
        try
        {
            foreach (var old in Directory.GetFiles(UndoDir, "before-import-*.zip")
                         .OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepUndo))
                File.Delete(old);
        }
        catch (Exception ex) { Program.LogIgnored("DataBackup.WriteUndoBackup", ex); }
        return path;
    }

    // ───────── 共通の部品 ─────────

    private static byte[]? ReadEntry(ZipArchiveEntry entry)
    {
        // 宣言された大きさは信用せず、実際に読んだ量で上限を確かめる
        using var s = entry.Open();
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        long total = 0;
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0)
        {
            total += n;
            if (total > MaxEntryBytes) return null;
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    private static byte[] StripBom(byte[] data)
        => data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? data[3..] : data;

    /// <summary>JSON として読めて、先頭がオブジェクトか配列のとき true</summary>
    private static bool IsValidJson(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(StripBom(data));
            return doc.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        }
        catch (JsonException) { return false; }
    }

    internal static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>scripts フォルダーに置いてよい名前か（フォルダーの区切りや使えない文字・Windows の予約名を含まない .user.js）</summary>
    private static bool IsSafeScriptName(string name)
        => name.Length is > 0 and <= 150
           && name.EndsWith(".user.js", StringComparison.OrdinalIgnoreCase)
           && name == Path.GetFileName(name)
           && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
           && !name.StartsWith('.') && !name.StartsWith(' ')
           && !ReservedNames.Contains(name.Split('.')[0].Trim());

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception ex) { Program.LogIgnored("DataBackup.TryDeleteDir", ex); }
    }
}
