using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>ユーザースクリプト冒頭の「// ==UserScript==」ブロックを解析した結果</summary>
public sealed class UserScriptMeta
{
    public string? Name { get; set; }
    public string? Version { get; set; }
    public string? Description { get; set; }
    public string? Author { get; set; }
    public string? Namespace { get; set; }
    public string RunAt { get; set; } = "document-end";
    public List<string> Match { get; } = new();
    public List<string> Include { get; } = new();
    public List<string> Exclude { get; } = new();
    public List<string> Require { get; } = new();
    public List<string> Grant { get; } = new();
    /// <summary>@resource 名前 URL（GM_getResourceText / GM_getResourceURL で使う）</summary>
    public List<(string Name, string Url)> Resource { get; } = new();
}

/// <summary>1つのスクリプトの設定（コード本体は scripts フォルダーの .user.js ファイルに保存する）</summary>
public sealed class UserScriptEntry
{
    public string File { get; set; } = "";
    /// <summary>自分で付けた名前（空なら @name を使う）</summary>
    public string? Name { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>true: すべてのサイト／false: Sites に書いたサイトだけ</summary>
    public bool AllSites { get; set; } = true;
    /// <summary>適用するサイト（1行に1つ。ホスト名、または @match 形式のURLパターン）</summary>
    public string Sites { get; set; } = "";
}

/// <summary>
/// ユーザースクリプトの保存・解析・実行。
/// 保存先: %LocalAppData%\NetCompass\scripts\*.user.js（設定は userscripts.json、@require の保存先は scripts-cache）
/// 実行はページの読み込みに合わせて ExecuteScriptAsync で行う（メインフレームのみ）
/// </summary>
public static class UserScripts
{
    public static readonly string Dir = Path.Combine(JsonFile.Dir, "scripts");
    private static readonly string ListPath = Path.Combine(JsonFile.Dir, "userscripts.json");
    private static readonly string ReqDir = Path.Combine(JsonFile.Dir, "scripts-cache");
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime Time, string Code, UserScriptMeta Meta)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> ReqCache = new();
    /// <summary>ダウンロード中の URL。終わったら（成功でも失敗でも）必ず外す</summary>
    private static readonly HashSet<string> Fetching = new();
    /// <summary>取得に失敗した URL → 失敗した時刻。FetchCooldown の間は再取得しない（ただし、その後は次の呼び出しでまた試す）</summary>
    private static readonly Dictionary<string, DateTime> FailedAt = new();
    private static readonly TimeSpan FetchCooldown = TimeSpan.FromSeconds(45);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static List<UserScriptEntry>? _list;

    private static readonly DeferredJsonWriter<List<UserScriptEntry>> Writer = new(
        ListPath, () => { lock (Gate) return List_.Select(Clone).ToList(); },
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));

    private static UserScriptEntry Clone(UserScriptEntry e) => new()
    { File = e.File, Name = e.Name, Enabled = e.Enabled, AllSites = e.AllSites, Sites = e.Sites };

    /// <summary>
    /// 一覧。最初の1回だけ読み込む。読み込み（ファイルの読み取り）は Gate の外で行う
    /// （Gate を持ったまま読むと、使用中のファイルを待つあいだ、ほかの処理や画面を巻き込んで止めてしまう）。
    /// Gate を持って List_ を使う処理は、先に EnsureLoaded() を呼んでおくこと
    /// </summary>
    private static List<UserScriptEntry> List_
    {
        get
        {
            lock (Gate) { if (_list != null) return _list; }
            var loaded = Load();
            lock (Gate) return _list ??= loaded;
        }
    }

    private static void EnsureLoaded() => _ = List_;

    // ───────────── 一覧 ─────────────

    private static List<UserScriptEntry> Load()
    {
        var l = new List<UserScriptEntry>();
        try
        {
            if (File.Exists(ListPath))
                l = JsonSerializer.Deserialize<List<UserScriptEntry>>(JsonFile.ReadAllText(ListPath)) ?? new();
        }
        catch (Exception ex) { JsonFile.Quarantine(ListPath, ex); }
        Sync(l);
        return l;
    }

    /// <summary>scripts フォルダーの中身と一覧をそろえる（手でファイルを入れた／消したときのため）</summary>
    private static void Sync(List<UserScriptEntry> l)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var files = Directory.GetFiles(Dir, "*.user.js").Select(p => Path.GetFileName(p)).ToList();
            l.RemoveAll(e => !files.Contains(e.File, StringComparer.OrdinalIgnoreCase));
            foreach (var f in files)
            {
                if (l.Any(e => string.Equals(e.File, f, StringComparison.OrdinalIgnoreCase))) continue;
                var meta = Read(f)?.Meta ?? new UserScriptMeta();
                var ne = new UserScriptEntry { File = f };
                ApplyDerivedScope(ne, meta);
                l.Add(ne);
            }
        }
        catch (Exception ex) { Program.LogIgnored("UserScripts.Sync", ex); }
    }

    /// <summary>@match / @include があれば、そのサイトだけに適用する設定にする（なければすべてのサイト）</summary>
    private static void ApplyDerivedScope(UserScriptEntry e, UserScriptMeta meta)
    {
        var pats = meta.Match.Concat(meta.Include).Distinct().ToList();
        e.AllSites = pats.Count == 0;
        e.Sites = string.Join("\n", pats);
    }

    /// <summary>有効なユーザースクリプトが1つでもあるか（無ければ、ページを開くたびの処理を丸ごと省く）</summary>
    public static bool HasEnabled() { EnsureLoaded(); lock (Gate) return List_.Any(e => e.Enabled); }

    public static List<UserScriptEntry> All() { EnsureLoaded(); lock (Gate) return List_.Select(Clone).ToList(); }

    /// <summary>指定したURLに現在適用されるスクリプトのファイル名（ページ内メニューの整理に使う）</summary>
    public static List<string> ApplicableFiles(string? url)
    {
        if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https")) return new();

        var files = new List<string>();
        foreach (var e in All())
        {
            if (e.Enabled && Read(e.File) is { } r && Applies(e, r.Meta, uri.AbsoluteUri, uri))
                files.Add(e.File);
        }
        return files;
    }

    /// <summary>終了時用: 溜まっている一覧（userscripts.json）の保存を書き終えるまで待つ</summary>
    public static void Flush() => Writer.Flush();

    public static void Rescan()
    {
        // フォルダーの確認とスクリプトの読み取りは、一覧の複製に対して Gate の外で行い、差分だけを Gate の中で反映する
        EnsureLoaded();
        List<UserScriptEntry> synced;
        lock (Gate) synced = List_.Select(Clone).ToList();
        Sync(synced);
        lock (Gate)
        {
            var l = List_;
            var keep = new HashSet<string>(synced.Select(e => e.File), StringComparer.OrdinalIgnoreCase);
            var have = new HashSet<string>(l.Select(e => e.File), StringComparer.OrdinalIgnoreCase);
            bool changed = l.RemoveAll(e => !keep.Contains(e.File)) > 0;
            foreach (var e in synced.Where(e => !have.Contains(e.File))) { l.Add(e); changed = true; }
            if (changed) Writer.Schedule();
        }
    }

    public static string DisplayName(UserScriptEntry e) =>
        !string.IsNullOrWhiteSpace(e.Name) ? e.Name! :
        Read(e.File)?.Meta.Name is { Length: > 0 } n ? n :
        e.File.EndsWith(".user.js", StringComparison.OrdinalIgnoreCase) ? e.File[..^8] : e.File;

    public static UserScriptMeta MetaOf(string file) => Read(file)?.Meta ?? new UserScriptMeta();
    public static string CodeOf(string file) => Read(file)?.Code ?? "";

    private static (string Code, UserScriptMeta Meta)? Read(string file)
    {
        try
        {
            var p = Path.Combine(Dir, file);
            var t = File.GetLastWriteTimeUtc(p);
            lock (Gate)
            {
                if (Cache.TryGetValue(file, out var c) && c.Time == t) return (c.Code, c.Meta);
            }
            // ファイルを読むのはロックの外で行う（使用中だと JsonFile.ReadAllText が待って読み直すので、
            // ロックを持ったままだと、ほかの処理や画面を巻き込んで止めてしまう）
            var code = JsonFile.ReadAllText(p);
            var meta = ParseMeta(code);
            lock (Gate) { Cache[file] = (t, code, meta); }   // t は読む前の更新日時。途中で変わっていても、次に読み直される
            return (code, meta);
        }
        catch (Exception ex) { Program.LogIgnored("UserScripts.Read", ex); return null; }
    }

    // ───────────── 追加・保存・削除 ─────────────

    /// <summary>
    /// コードと設定を保存する。existing が null なら新規（ファイル名は @name から決める）。
    /// derive=true なら、適用先を @match / @include から決める（新規で、適用先を自分で触っていないとき）
    /// </summary>
    public static UserScriptEntry Save(UserScriptEntry? existing, string code, string? name, bool all, string sites, bool derive)
    {
        var meta = ParseMeta(code);
        var file = existing?.File ?? UniqueFile(meta.Name);
        Directory.CreateDirectory(Dir);
        JsonFile.WriteAtomic(Path.Combine(Dir, file), code);   // 一時ファイル経由（途中で終了しても、スクリプトが壊れない）
        EnsureLoaded();
        lock (Gate)
        {
            var l = List_;
            var e = l.FirstOrDefault(x => string.Equals(x.File, file, StringComparison.OrdinalIgnoreCase));
            if (e == null) { e = new UserScriptEntry { File = file }; l.Add(e); }
            e.AllSites = all;
            e.Sites = sites.Trim();
            if (derive && meta.Match.Count + meta.Include.Count > 0) ApplyDerivedScope(e, meta);
            var n = name?.Trim();
            e.Name = string.IsNullOrEmpty(n) || n == meta.Name ? null : n;
            Cache.Remove(file);
            FailedAt.Clear();   // 保存し直したときは、失敗のクールダウンを待たずにすぐ試す
            Writer.Schedule();
            EnsureRequires(meta);
            return Clone(e);
        }
    }

    public static void SetEnabled(string file, bool on)
    {
        EnsureLoaded();
        lock (Gate)
        {
            var e = List_.FirstOrDefault(x => string.Equals(x.File, file, StringComparison.OrdinalIgnoreCase));
            if (e == null || e.Enabled == on) return;
            e.Enabled = on;
            Writer.Schedule();
            if (on) { FailedAt.Clear(); if (Read(file) is { } r) EnsureRequires(r.Meta); }
        }
    }

    /// <summary>
    /// スクリプトを削除する。ファイルを先に消し、消せたときだけ一覧から外す。
    /// 消せなかったとき（使用中など）に一覧だけ外すと、次の Sync で「手で入れたファイル」として有効な状態で復活してしまうため、
    /// 一覧には残して無効にし、false を返す
    /// </summary>
    public static bool Delete(string file)
    {
        EnsureLoaded();
        try { File.Delete(Path.Combine(Dir, file)); }   // 無いファイルの削除は例外にならない
        catch (Exception ex)
        {
            Program.LogIgnored("UserScripts.Delete", ex);
            lock (Gate)
            {
                var e = List_.FirstOrDefault(x => string.Equals(x.File, file, StringComparison.OrdinalIgnoreCase));
                if (e != null && e.Enabled) { e.Enabled = false; Writer.Schedule(); }
            }
            return false;
        }
        lock (Gate)
        {
            List_.RemoveAll(x => string.Equals(x.File, file, StringComparison.OrdinalIgnoreCase));
            Cache.Remove(file);
            Writer.Schedule();
        }
        return true;
    }

    private static string UniqueFile(string? name)
    {
        var b = FileNames.Clean(name);
        if (b.Length > 60) b = b[..60].TrimEnd();
        if (b.Length == 0) b = "script";
        // CON / NUL / COM1 など、Windows の予約名は拡張子が付いてもデバイスとして扱われる（保存に失敗する）ので、避ける
        b = FileNames.AvoidReserved(b);
        var f = b + ".user.js";
        for (int i = 2; File.Exists(Path.Combine(Dir, f)); i++) f = $"{b}-{i}.user.js";
        return f;
    }

    // ───────────── ヘッダーの解析 ─────────────

    private static readonly Regex BlockRe = new(@"//\s*==UserScript==(.*?)//\s*==/UserScript==", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex LineRe = new(@"^\s*//\s*@([\w:\-]+)(?:[ \t]+(.*?))?\s*$", RegexOptions.Multiline | RegexOptions.Compiled);

    public static UserScriptMeta ParseMeta(string code)
    {
        var m = new UserScriptMeta();
        var b = BlockRe.Match(code);
        if (!b.Success) return m;
        foreach (Match l in LineRe.Matches(b.Groups[1].Value))
        {
            var val = l.Groups[2].Value.Trim();
            if (val.Length == 0) continue;
            switch (l.Groups[1].Value.ToLowerInvariant())
            {
                case "name": m.Name ??= val; break;
                case "version": m.Version ??= val; break;
                case "description": m.Description ??= val; break;
                case "author": m.Author ??= val; break;
                case "namespace": m.Namespace ??= val; break;
                case "run-at": m.RunAt = val.ToLowerInvariant().Replace("_", "-"); break;
                case "match": m.Match.Add(val); break;
                case "include": m.Include.Add(val); break;
                case "exclude": case "exclude-match": m.Exclude.Add(val); break;
                case "require": m.Require.Add(Upgrade(val.StartsWith("//") ? "https:" + val : val)); break;
                case "grant": m.Grant.Add(val); break;
                case "resource":
                    var rp = val.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                    if (rp.Length == 2) m.Resource.Add((rp[0], Upgrade(rp[1].StartsWith("//") ? "https:" + rp[1] : rp[1])));
                    break;
            }
        }
        return m;
    }

    // ───────────── 適用先の判定 ─────────────

    private static bool IsRegexPattern(string p) => p.Length > 2 && p[0] == '/' && p[^1] == '/';

    /// <summary>
    /// Sites の文字列を、1つ1つのパターンに分ける。区切りは改行。
    /// 正規表現（/.../）はカンマを含みうる（例: /a{1,3}/）ので分けない。
    /// それ以外の行は、カンマ区切りで書かれた古い設定のためにカンマでも分ける
    /// </summary>
    public static List<string> SplitSites(string? sites)
    {
        var res = new List<string>();
        foreach (var line in (sites ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            if (IsRegexPattern(t)) { res.Add(t); continue; }
            // URL パターン（/ を含む）は、URL の中にカンマがありうる（例: .../@35.6,139.7*）ので、
            // 「次のパターンがスキーム://で始まる」ときだけカンマで分ける。ホスト名だけの行は、これまでどおりカンマで分ける
            var parts = t.Contains('/') ? CommaBeforeScheme.Split(t) : t.Split(',', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                var p = part.Trim();
                if (p.Length > 0) res.Add(p);
            }
        }
        return res;
    }

    private static readonly Regex CommaBeforeScheme = new(@",\s*(?=[A-Za-z*][A-Za-z0-9+.*\-]*://)", RegexOptions.Compiled);

    private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(200);

    /// <summary>* だけがワイルドカードのパターンを、全体一致の正規表現にして調べる</summary>
    private static bool Glob(string pattern, string text)
    {
        var rx = "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$";
        return Regex.IsMatch(text, rx, RegexOptions.IgnoreCase | RegexOptions.Singleline, RxTimeout);
    }

    /// <summary>@match / @include 形式（スキーム://ホスト/パス）。スキーム・ホスト・パスを別々に判定する</summary>
    private static bool MatchUrlPattern(string pat, Uri uri)
    {
        int sep = pat.IndexOf("://", StringComparison.Ordinal);
        var scheme = pat[..sep];
        var rest = pat[(sep + 3)..];
        int slash = rest.IndexOf('/');
        var hostPat = slash < 0 ? rest : rest[..slash];
        var pathPat = slash < 0 ? "/" : rest[slash..];

        // スキーム: * は http と https だけ
        if (scheme == "*") { if (uri.Scheme != "http" && uri.Scheme != "https") return false; }
        else if (!Glob(scheme, uri.Scheme)) return false;

        // ホスト: *.example.com は example.com 自身とそのサブドメインに当たる
        string host = uri.Host;
        int colon = hostPat.LastIndexOf(':');
        if (colon >= 0 && !hostPat.EndsWith("]"))   // ポート指定あり（IPv6 の ] で終わる形は除く）
        {
            if (!Glob(hostPat[(colon + 1)..], uri.Port.ToString())) return false;
            hostPat = hostPat[..colon];
        }
        if (hostPat.Length == 0) return false;
        if (hostPat != "*")
        {
            if (hostPat.StartsWith("*.") && hostPat.IndexOf('*', 2) < 0)
            {
                var b = hostPat[2..];
                if (!(host.Equals(b, StringComparison.OrdinalIgnoreCase)
                      || host.EndsWith("." + b, StringComparison.OrdinalIgnoreCase))) return false;
            }
            else if (!Glob(hostPat, host)) return false;
        }

        // パス（クエリを含む。# 以降は対象外）
        return Glob(pathPat, uri.PathAndQuery);
    }

    private static bool Hit(string pat, string url, Uri uri)
    {
        pat = pat.Trim();
        if (pat.Length == 0) return false;
        if (pat == "*" || pat == "<all_urls>") return true;
        try
        {
            if (IsRegexPattern(pat))   // /正規表現/
                return Regex.IsMatch(url, pat[1..^1], RegexOptions.IgnoreCase, RxTimeout);
            if (!pat.Contains("://") && pat.Contains('/')) pat = "*://" + pat;
            if (pat.Contains("://")) return MatchUrlPattern(pat, uri);
            var h = pat.ToLowerInvariant();   // ホスト名（サブドメインも含む）
            if (h.StartsWith("*.")) h = h[2..];
            return uri.Host == h || uri.Host.EndsWith("." + h);
        }
        catch (Exception) { return false; }
    }

    private static bool Applies(UserScriptEntry e, UserScriptMeta meta, string url, Uri uri)
    {
        if (meta.Exclude.Any(p => Hit(p, url, uri))) return false;
        if (e.AllSites) return true;
        return SplitSites(e.Sites).Any(p => Hit(p, url, uri));
    }

    // ───────────── 実行 ─────────────

    /// <summary>@require / @resource の取得を待つ上限（初めて使うときだけ。ページの表示は止めない）</summary>
    private static readonly TimeSpan DepWait = TimeSpan.FromSeconds(15);

    /// <summary>
    /// このURLのページで実行するスクリプト（1本ずつ別の文字列。1本が壊れていても、ほかに影響しない）。
    /// @require / @resource をまだ取得していないスクリプトは、取得が終わるまで待ってから返す
    /// （ライブラリなしで動かして ReferenceError で終わり、そのページでは二度と動かない、ということを防ぐ）。
    /// 取得できなかったものは今回は返さない。次にこのページで呼ばれたとき（DOMContentLoaded など）に、もう一度試す。
    /// 取得済みなら待たずにすぐ返すので、document-start の実行は遅れない
    /// </summary>
    public static async Task<List<string>> BuildAsync(string? url, bool startOnly)
    {
        var res = new List<string>();
        if (url == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")) return res;
        foreach (var e in All())
        {
            if (!e.Enabled || Read(e.File) is not { } r) continue;
            if (startOnly && r.Meta.RunAt != "document-start") continue;
            if (!Applies(e, r.Meta, uri.AbsoluteUri, uri)) continue;
            var deps = r.Meta.Require.Concat(r.Meta.Resource.Select(x => x.Url)).Distinct().ToList();
            if (deps.Count > 0 && !await WaitForDeps(deps))
            {
                Program.LogIgnored("UserScripts.BuildAsync",
                    new InvalidOperationException($"@require / @resource を取得できていないため、{e.File} は今回は実行しません"));
                continue;
            }
            res.Add(Wrap(e, r.Meta, r.Code));
        }
        return res;
    }

    /// <summary>deps（@require / @resource の URL）がすべて手元にそろうのを待つ。そろえば true</summary>
    private static async Task<bool> WaitForDeps(List<string> deps)
    {
        var pending = new List<Task>();
        foreach (var u in deps)
        {
            if (ReadRequire(u) != null) continue;   // 無ければ、ここで裏の取得が始まる
            lock (Gate) { if (Downloads.TryGetValue(u, out var t)) pending.Add(t); }
        }
        if (pending.Count > 0)
            await Task.WhenAny(Task.WhenAll(pending), Task.Delay(DepWait));
        foreach (var u in deps)
            if (ReadRequire(u) == null) return false;
        return true;
    }

    private static string J(string? s) => JsonSerializer.Serialize(s ?? "");

    private static string Wrap(UserScriptEntry e, UserScriptMeta m, string code)
    {
        // @resource: 文字として読めるものだけ GM_getResourceText 用に埋め込む（画像などは、元の URL を返す）
        var resText = new Dictionary<string, string>();
        var resUrl = new Dictionary<string, string>();
        foreach (var (n, u) in m.Resource)
        {
            resUrl[n] = u;
            if (ReadRequire(u) is { Length: > 0 and <= 500_000 } rt && !rt.Contains('\uFFFD')) resText[n] = rt;
        }

        var sb = new StringBuilder(code.Length + 8000);
        sb.Append("(function(){try{var __w=window,__G=__w.__ncUS||(__w.__ncUS={}),__ID=").Append(J(e.File))
          .Append(";var __S=__G[__ID];if(__S&&__S.executed)return;__S=__G[__ID]={executed:true,menus:[]};var __INFO={script:{name:").Append(J(DisplayName(e)))
          .Append(",version:").Append(J(m.Version)).Append(",description:").Append(J(m.Description))
          .Append(",namespace:").Append(J(m.Namespace)).Append(",author:").Append(J(m.Author))
          .Append(",grant:").Append(JsonSerializer.Serialize(m.Grant))
          .Append("},scriptHandler:'NetCompass',version:'1'};")
          .Append("var __RES=").Append(JsonSerializer.Serialize(resText))
          .Append(",__RESU=").Append(JsonSerializer.Serialize(resUrl)).Append(';')
          .Append(Shim)
          .Append("(function(GM_info,GM_getValue,GM_setValue,GM_deleteValue,GM_listValues,GM_addStyle,GM_log,GM_registerMenuCommand,GM_openInTab,GM_setClipboard,GM_xmlhttpRequest,GM,unsafeWindow,")
          .Append("GM_addValueChangeListener,GM_removeValueChangeListener,GM_notification,GM_download,GM_getResourceText,GM_getResourceURL,GM_getTab,GM_saveTab,GM_getTabs,GM_unregisterMenuCommand,GM_addElement,GM_addValue){");
        foreach (var u in m.Require) if (ReadRequire(u) is { } t) sb.Append(t).Append("\n;\n");
        sb.Append(code).Append("\n}).call(__w,__INFO,__gv,__sv,__dv,__lv,__css,__log,__reg,__opn,__clip,__xhr,__GM,__w,")
          .Append("__vcl,__vcr,__ntf,__dl,__rt,__ru,__gt,__st,__gts,__unreg,__el,__sv);")
          .Append("}catch(e){console.error('[NetCompass UserScript] '+").Append(J(e.File)).Append(",e)}})();");
        return sb.ToString();
    }

    /// <summary>
    /// GM_* 関数の簡易版（値の保存はそのサイトの localStorage）。
    /// GM_xmlhttpRequest は fetch で代用するので、CORS で許されない通信はできない
    /// （ページと同じ場所で動かしているため。アプリ側で代わりに通信する橋を作ると、ページ自身からも使えてしまうので付けていない）
    /// </summary>
    private const string Shim = """
var __K='ncus:'+__ID+':',__L={},__LN=0,__LW=0,__MC=0,__S=__G[__ID],
__nv=function(k,o,n,r){for(var i in __L){var l=__L[i];if(l.k===k){try{l.f(k,o,n,r)}catch(e){console.error(e)}}}},
__gv=function(k,d){try{var v=localStorage.getItem(__K+k);return v===null?d:JSON.parse(v)}catch(e){return d}},
__sv=function(k,v){var o=__gv(k);try{localStorage.setItem(__K+k,JSON.stringify(v))}catch(e){}__nv(k,o,v,false)},
__dv=function(k){var o=__gv(k);try{localStorage.removeItem(__K+k)}catch(e){}__nv(k,o,undefined,false)},
__lv=function(){var r=[];try{for(var i=0;i<localStorage.length;i++){var k=localStorage.key(i);if(k.indexOf(__K)===0)r.push(k.slice(__K.length))}}catch(e){}return r},
__vcl=function(k,f){if(!__LW){__LW=1;try{window.addEventListener('storage',function(ev){if(ev.key&&ev.key.indexOf(__K)===0){var p=function(s){try{return s===null?undefined:JSON.parse(s)}catch(e){return undefined}};__nv(ev.key.slice(__K.length),p(ev.oldValue),p(ev.newValue),true)}})}catch(e){}}var i=++__LN;__L[i]={k:k,f:f};return i},
__vcr=function(i){delete __L[i]},
__css=function(t){var s=document.createElement('style');s.textContent=t;(document.head||document.documentElement).appendChild(s);return s},
__el=function(p,t,a){if(typeof p==='string'){a=t;t=p;p=document.head||document.documentElement}var e=document.createElement(t);if(a)for(var k in a){if(k==='textContent')e.textContent=a[k];else e.setAttribute(k,a[k])}p.appendChild(e);return e},
__log=function(){console.log.apply(console,arguments)},
__noop=function(){},
__reg=function(c,f){if(typeof f!=='function')return null;var i=++__MC;__S.menus.push({id:i,caption:String(c||''),run:f});return i},
__unreg=function(i){__S.menus=__S.menus.filter(function(m){return m.id!==i})},
__opn=function(u){return window.open(u,'_blank')},
__clip=function(t){try{navigator.clipboard.writeText(String(t))}catch(e){}},
__nlog=function(o){console.log('[NetCompass UserScript] notification: '+(o.title||'')+' '+(o.text||''))},
__ntf=function(a,t,i,c){var o=(typeof a==='object'&&a)?a:{text:a,title:t,image:i,onclick:c};if(typeof t==='function')o.ondone=t;var f=function(){try{var n=new Notification(o.title||'',{body:o.text||'',icon:o.image});n.onclick=function(){o.onclick&&o.onclick();o.ondone&&o.ondone(true)};n.onclose=function(){o.ondone&&o.ondone(false)};if(o.timeout>0)setTimeout(function(){n.close()},o.timeout)}catch(e){__nlog(o)}};try{if(window.Notification&&Notification.permission==='granted')f();else if(window.Notification&&Notification.permission!=='denied')Notification.requestPermission().then(function(p){p==='granted'?f():__nlog(o)});else __nlog(o)}catch(e){__nlog(o)}},
__dl=function(a,n){var o=typeof a==='string'?{url:a,name:n}:(a||{});var save=function(h){var l=document.createElement('a');l.href=h;l.download=o.name||'';l.style.display='none';(document.body||document.documentElement).appendChild(l);l.click();setTimeout(function(){l.remove()},1000)};fetch(o.url,{credentials:'include'}).then(function(r){return r.blob()}).then(function(b){var u=URL.createObjectURL(b);save(u);setTimeout(function(){URL.revokeObjectURL(u)},60000);o.onload&&o.onload({})}).catch(function(e){try{save(o.url);o.onload&&o.onload({})}catch(x){o.onerror&&o.onerror({error:'not_succeeded',details:String(e)})}});return{abort:function(){}}},
__rt=function(n){return Object.prototype.hasOwnProperty.call(__RES,n)?__RES[n]:null},
__ru=function(n){return Object.prototype.hasOwnProperty.call(__RESU,n)?__RESU[n]:null},
__gt=function(f){var o={};try{var s=sessionStorage.getItem(__K+'tab');if(s)o=JSON.parse(s)}catch(e){}if(f)f(o);return o},
__st=function(o){try{sessionStorage.setItem(__K+'tab',JSON.stringify(o||{}))}catch(e){}},
__gts=function(f){var r={};r[0]=__gt();if(f)f(r);return r},
__xhr=function(o){var c=new AbortController(),done=0,tm=0;if(o.timeout>0)tm=setTimeout(function(){if(!done){done=1;c.abort();o.ontimeout&&o.ontimeout({error:'timeout'});o.onloadend&&o.onloadend({error:'timeout'})}},o.timeout);fetch(o.url,{method:o.method||'GET',headers:o.headers,body:o.data,signal:c.signal,credentials:o.anonymous?'omit':'include'}).then(function(r){return r.text().then(function(t){if(done)return;done=1;clearTimeout(tm);var h='';try{r.headers.forEach(function(v,k){h+=k+': '+v+'\r\n'})}catch(e){}var x={status:r.status,statusText:r.statusText,responseText:t,response:t,finalUrl:r.url,readyState:4,responseHeaders:h};if(o.responseType==='json'){try{x.response=JSON.parse(t)}catch(e){}}o.onload&&o.onload(x);o.onloadend&&o.onloadend(x)})}).catch(function(e){if(done)return;done=1;clearTimeout(tm);o.onerror&&o.onerror(e);o.onloadend&&o.onloadend(e)});return{abort:function(){if(!done){done=1;c.abort();o.onabort&&o.onabort({})}}}},
__GM={info:__INFO,log:__log,openInTab:__opn,setClipboard:__clip,registerMenuCommand:__reg,unregisterMenuCommand:__unreg,addElement:__el,
getValue:function(k,d){return Promise.resolve(__gv(k,d))},setValue:function(k,v){__sv(k,v);return Promise.resolve()},
deleteValue:function(k){__dv(k);return Promise.resolve()},listValues:function(){return Promise.resolve(__lv())},
addValueChangeListener:function(k,f){return Promise.resolve(__vcl(k,f))},removeValueChangeListener:function(i){__vcr(i);return Promise.resolve()},
addStyle:function(t){return Promise.resolve(__css(t))},
notification:function(a,t,i,c){__ntf(a,t,i,c);return Promise.resolve()},
download:function(a,n){return Promise.resolve(__dl(a,n))},
getResourceText:function(n){return Promise.resolve(__rt(n))},getResourceUrl:function(n){return Promise.resolve(__ru(n))},getResourceURL:function(n){return Promise.resolve(__ru(n))},
getTab:function(){return Promise.resolve(__gt())},saveTab:function(o){__st(o);return Promise.resolve()},getTabs:function(){return Promise.resolve(__gts())},
xmlHttpRequest:function(o){return new Promise(function(a,b){__xhr(Object.assign({},o,{onload:a,onerror:b}))})}};
""";

    // ───────────── @require / @resource（ダウンロードして保存しておく） ─────────────

    /// <summary>取得してよい宛先か。通信の途中で書き換えられないよう https だけ（このPC内の http は、開発用に許す）</summary>
    private static bool IsSecureSource(Uri u)
        => u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback);

    /// <summary>
    /// @require / @resource の http:// は https:// に読み替える。保存先の名前も変わるので、
    /// 以前 http で取得して保存した内容は使われない
    /// </summary>
    private static string Upgrade(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttp || u.IsLoopback) return url;
        return new UriBuilder(u) { Scheme = Uri.UriSchemeHttps, Port = u.IsDefaultPort ? -1 : u.Port }.Uri.AbsoluteUri;
    }

    private static string ReqPath(string url) =>
        Path.Combine(ReqDir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))) + ".js");

    /// <summary>取得中のダウンロード（URL → Task）。Gate の中でだけ触る。BuildAsync が完了を待つのに使う</summary>
    private static readonly Dictionary<string, Task> Downloads = new();

    // 一度取得した @require / @resource は、自動では取り直さない（配布元で差し替えられても、そのまま動かないように）。
    // 新しい版を使うときは、URL（版の番号など）を変える

    /// <summary>URL の末尾に「#sha256=…」（sha384・sha512 も可。16進か Base64）があれば、内容が一致するときだけ使う</summary>
    private static bool HashMatches(string url, byte[] data)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        foreach (var part in u.Fragment.TrimStart('#').Split(new[] { ',', ';', '&' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(part, @"^(sha256|sha384|sha512)[=-](.+)$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var hash = m.Groups[1].Value.ToLowerInvariant() switch
            { "sha256" => SHA256.HashData(data), "sha384" => SHA384.HashData(data), _ => SHA512.HashData(data) };
            var want = Uri.UnescapeDataString(m.Groups[2].Value);
            return string.Equals(want, Convert.ToHexString(hash), StringComparison.OrdinalIgnoreCase) || want == Convert.ToBase64String(hash);
        }
        return true;   // 指定が無ければ照合しない
    }

    /// <summary>
    /// 取得した（または保存してあった）内容が、そのまま使えそうか。
    /// 空のもの、および .js / .mjs の URL なのに HTML が返ってきたもの（ログイン画面・エラー画面・Wi-Fi の認証ページなど）は使えない。
    /// そのまま保存すると、以後ずっとそれが「ライブラリ」として読み込まれ、スクリプトが構文エラーで動かなくなるため
    /// </summary>
    private static bool IsUsableRequire(string url, string text)
    {
        var t = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (t.Length == 0) return false;
        if (Uri.TryCreate(url, UriKind.Absolute, out var u)
            && (u.AbsolutePath.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || u.AbsolutePath.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase))
            && (t.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || t.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("<head", StringComparison.OrdinalIgnoreCase) || t.StartsWith("<body", StringComparison.OrdinalIgnoreCase)))
            return false;
        return true;
    }

    private static string? ReadRequire(string url)
    {
        lock (Gate)
        {
            if (ReqCache.TryGetValue(url, out var c)) return c;
        }
        // ファイルを読むのはロックの外で行う
        string? text = null;
        try
        {
            var p = ReqPath(url);
            if (File.Exists(p))
            {
                text = File.ReadAllText(p);   // ダウンロードは一時ファイル経由で保存するので、書きかけを読むことはない
                if (!IsUsableRequire(url, text) || !HashMatches(url, File.ReadAllBytes(p)))
                {
                    // 以前の版で保存された、HTML や空のファイル。捨てて取り直す
                    text = null;
                    try { File.Delete(p); } catch (Exception ex) { Program.LogIgnored("UserScripts.ReadRequire.Delete", ex); }
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("UserScripts.ReadRequire", ex); }
        lock (Gate)
        {
            if (text != null)
            {
                ReqCache[url] = text;
                return text;
            }
            Fetch(url);   // まだ無ければ裏でダウンロード（取得が終わるまで BuildAsync が待つ）
            return null;
        }
    }

    private static void EnsureRequires(UserScriptMeta m)
    {
        foreach (var u in m.Require.Concat(m.Resource.Select(x => x.Url)))
        {
            lock (Gate) { if (!ReqCache.ContainsKey(u) && !File.Exists(ReqPath(u))) Fetch(u); }
        }
    }

    /// <summary>ダウンロードを裏で始める（Gate を持って呼ぶこと）</summary>
    private static void Fetch(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsSecureSource(uri)) return;
        if (FailedAt.TryGetValue(url, out var failed) && DateTime.UtcNow - failed < FetchCooldown) return;   // 失敗直後はクールダウン中
        if (!Fetching.Add(url)) return;   // ダウンロード中
        Downloads[url] = Task.Run(async () =>
        {
            var ok = false;
            try
            {
                using var res = await Http.GetAsync(uri);
                res.EnsureSuccessStatusCode();
                if (res.RequestMessage?.RequestUri is not { } final || !IsSecureSource(final)) return;   // 転送先も確かめる
                var bytes = await res.Content.ReadAsByteArrayAsync();
                if (bytes.Length > 3_000_000) return;   // 大きすぎるものは失敗扱い（finally でクールダウンに入る）
                var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                if (!IsUsableRequire(url, text) || !HashMatches(url, bytes)) return;   // 空・HTML は保存しない（失敗扱い。古い保存があれば、それをそのまま使い続ける）
                // 一時ファイルに書いてから置き換える（書き込み途中のファイルを、ほかのページの読み込みが読んで、
                // 壊れたライブラリのまま ReqCache に残ってしまうのを防ぐ）
                JsonFile.WriteAtomic(ReqPath(url), bytes);
                lock (Gate) { ReqCache[url] = text; }   // 取り直したときは、次にページを開いたときから新しい内容を使う
                ok = true;
            }
            catch (Exception ex) { Program.LogIgnored("UserScripts.Fetch", ex); }
            finally
            {
                lock (Gate)
                {
                    Fetching.Remove(url);   // 失敗しても外す（残すと、再起動するまで二度と取得されない）
                    if (ok) FailedAt.Remove(url); else FailedAt[url] = DateTime.UtcNow;
                    Downloads.Remove(url);
                }
            }
        });
    }
}
