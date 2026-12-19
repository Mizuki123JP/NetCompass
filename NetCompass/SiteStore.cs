using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetCompass;

/// <summary>1つのサイト（オリジン）に覚えさせた権限・設定</summary>
public class SiteEntry
{
    /// <summary>例: https://example.com（小文字・ポート付き）</summary>
    public string Origin { get; set; } = "";
    /// <summary>権限の種類（Camera など）→ "Allow" / "Deny"。無ければ「毎回確認」</summary>
    public Dictionary<string, string> Permissions { get; set; } = new();
    /// <summary>ポップアップ: "Allow"=許可 / "Block"=ブロック / null=環境設定に従う</summary>
    public string? Popups { get; set; }
    /// <summary>広告ブロック: "On"=ブロックする / "Off"=ブロックしない / null=環境設定に従う</summary>
    public string? Ads { get; set; }
    /// <summary>拡大率（1.0 = 100%）。0 は「既定」</summary>
    public double Zoom { get; set; }
    /// <summary>true のとき、このサイトのタブを自動休止の対象から除外する（手動休止には影響しない）</summary>
    public bool PreventAutoSleep { get; set; }
    /// <summary>true のとき、このサイトのページの本文を、履歴の本文検索用に保存しない</summary>
    public bool NoTextIndex { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Permissions.Count == 0 && Popups == null && Ads == null && Zoom <= 0 && !PreventAutoSleep && !NoTextIndex;

    public SiteEntry Clone() => new()
    {
        Origin = Origin,
        Permissions = new Dictionary<string, string>(Permissions),
        Popups = Popups,
        Ads = Ads,
        Zoom = Zoom,
        PreventAutoSleep = PreventAutoSleep,
        NoTextIndex = NoTextIndex,
    };
}

/// <summary>
/// サイトごとの権限・設定の保存先（旧 PermissionStore の後継）。
///  ・権限: カメラ・マイク・位置情報・通知・クリップボードの読み取り（許可 / ブロック / 毎回確認）
///  ・ポップアップ・広告ブロック: 環境設定の値を、サイトごとに上書きする
///  ・拡大率: サイトごとに覚える
/// 保存先: %LocalAppData%\NetCompass\sites.json
/// 旧形式の permissions.json（"オリジン|種類" → true/false）は、初回に自動で引き継ぐ
/// すべて UI スレッドから呼ぶこと
/// </summary>
public static class SiteStore
{
    /// <summary>管理できる権限（キーは WebView2 の CoreWebView2PermissionKind の名前）</summary>
    public static readonly (string Key, string Label)[] PermissionKinds =
    {
        ("Camera", "カメラ"),
        ("Microphone", "マイク"),
        ("Geolocation", "位置情報"),
        ("Notifications", "通知"),
        ("ClipboardRead", "クリップボードの読み取り"),
    };

    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetCompass");
    private static readonly string FilePath = Path.Combine(Dir, "sites.json");
    private static readonly string OldFilePath = Path.Combine(Dir, "permissions.json");

    private static readonly Dictionary<string, SiteEntry> Items = new(StringComparer.OrdinalIgnoreCase);

    // 変更のたびに書き直さないよう、保存はまとめて・バックグラウンドで行う
    private static readonly DeferredJsonWriter<SiteEntry[]> Writer = new(
        FilePath, Snapshot, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5));

    /// <summary>内容が変わったとき（管理画面の表示を更新するため）</summary>
    public static event Action? Changed;

    static SiteStore() => Load();

    // ───────── 読み込み・保存 ─────────

    private static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var list = JsonSerializer.Deserialize<List<SiteEntry>>(JsonFile.ReadAllText(FilePath));
                if (list != null)
                    foreach (var e in list)
                    {
                        if (string.IsNullOrWhiteSpace(e.Origin)) continue;
                        e.Permissions ??= new Dictionary<string, string>();
                        Items[e.Origin] = e;
                    }
                return;
            }

            // 旧形式（permissions.json）の引き継ぎ。旧ファイルはそのまま残す
            if (File.Exists(OldFilePath))
            {
                var old = JsonSerializer.Deserialize<Dictionary<string, bool>>(JsonFile.ReadAllText(OldFilePath));
                if (old == null) return;
                foreach (var kv in old)
                {
                    int i = kv.Key.LastIndexOf('|');
                    if (i <= 0 || i >= kv.Key.Length - 1) continue;
                    var e = GetOrCreate(kv.Key.Substring(0, i));
                    e.Permissions[kv.Key.Substring(i + 1)] = kv.Value ? "Allow" : "Deny";
                }
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(FilePath, ex); }
    }

    private static SiteEntry[] Snapshot()
        => Items.Values.Where(e => !e.IsEmpty).Select(e => e.Clone())
                .OrderBy(e => e.Origin, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>溜まっている保存を書き終える（アプリ終了時に呼ぶ）</summary>
    public static void Flush() => Writer.Flush();

    private static void Touch()
    {
        Writer.Schedule();
        Changed?.Invoke();
    }

    // ───────── オリジン ─────────

    /// <summary>URL から「サイト」を表す文字列（https://example.com など）を作る。対象外のURLは空文字</summary>
    public static string OriginOf(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "";
        if (u.Scheme != "http" && u.Scheme != "https" && u.Scheme != "file") return "";
        return u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    /// <summary>一覧に表示する名前（https は「example.com」、http はそのまま、ローカルファイルは専用の表記）</summary>
    public static string DisplayName(string origin)
    {
        if (origin.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return origin.Substring(8);
        if (origin.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return "ローカルファイル";
        return origin;
    }

    // ───────── 参照 ─────────

    /// <summary>設定のあるサイトの一覧（複製。並び順はオリジン順）</summary>
    public static List<SiteEntry> All()
        => Items.Values.Where(e => !e.IsEmpty).Select(e => e.Clone())
                .OrderBy(e => e.Origin, StringComparer.OrdinalIgnoreCase).ToList();

    public static SiteEntry? Get(string origin)
        => Items.TryGetValue(origin, out var e) ? e.Clone() : null;

    /// <summary>許可=true / ブロック=false / 未設定（毎回確認）=null</summary>
    public static bool? GetPermission(string origin, string kind)
    {
        if (Items.TryGetValue(origin, out var e) && e.Permissions.TryGetValue(kind, out var v))
            return v == "Allow";
        return null;
    }

    /// <summary>ポップアップ: 許可=true / ブロック=false / 環境設定に従う=null</summary>
    public static bool? PopupsAllowed(string origin)
    {
        if (Items.TryGetValue(origin, out var e))
        {
            if (e.Popups == "Allow") return true;
            if (e.Popups == "Block") return false;
        }
        return null;
    }

    /// <summary>広告ブロック: ブロックする=true / しない=false / 環境設定に従う=null</summary>
    public static bool? AdsEnabled(string origin)
    {
        if (Items.TryGetValue(origin, out var e))
        {
            if (e.Ads == "On") return true;
            if (e.Ads == "Off") return false;
        }
        return null;
    }

    public static double? GetZoom(string origin)
    {
        if (Items.TryGetValue(origin, out var e) && e.Zoom > 0) return e.Zoom;
        return null;
    }

    /// <summary>このサイトのタブを自動休止から除外するか</summary>
    public static bool PreventsAutoSleep(string origin)
        => Items.TryGetValue(origin, out var e) && e.PreventAutoSleep;

    /// <summary>このサイトのページの本文を、本文検索用に保存しないか</summary>
    public static bool TextIndexExcluded(string origin)
        => Items.TryGetValue(origin, out var e) && e.NoTextIndex;

    // ───────── 変更 ─────────

    private static SiteEntry GetOrCreate(string origin)
    {
        if (!Items.TryGetValue(origin, out var e))
            Items[origin] = e = new SiteEntry { Origin = origin };
        return e;
    }

    /// <summary>何も設定が残っていないサイトは、一覧から消す</summary>
    private static void Prune(SiteEntry e)
    {
        if (e.IsEmpty) Items.Remove(e.Origin);
    }

    /// <summary>allow: 許可=true / ブロック=false / null で「毎回確認」に戻す</summary>
    public static void SetPermission(string origin, string kind, bool? allow)
    {
        if (string.IsNullOrEmpty(origin)) return;
        var e = GetOrCreate(origin);
        if (allow == null) e.Permissions.Remove(kind);
        else e.Permissions[kind] = allow.Value ? "Allow" : "Deny";
        Prune(e);
        Touch();
    }

    public static void SetPopups(string origin, bool? allow)
    {
        if (string.IsNullOrEmpty(origin)) return;
        var e = GetOrCreate(origin);
        e.Popups = allow == null ? null : allow.Value ? "Allow" : "Block";
        Prune(e);
        Touch();
    }

    public static void SetAds(string origin, bool? enabled)
    {
        if (string.IsNullOrEmpty(origin)) return;
        var e = GetOrCreate(origin);
        e.Ads = enabled == null ? null : enabled.Value ? "On" : "Off";
        Prune(e);
        Touch();
    }

    /// <summary>factor: 1.0 = 100%。null で「既定」に戻す</summary>
    public static void SetZoom(string origin, double? factor)
    {
        if (string.IsNullOrEmpty(origin)) return;
        var e = GetOrCreate(origin);
        e.Zoom = factor.HasValue && factor.Value > 0 ? Math.Clamp(factor.Value, 0.25, 5.0) : 0;
        Prune(e);
        Touch();
    }

    /// <summary>サイトのタブを自動休止から除外するか</summary>
    public static void SetPreventAutoSleep(string origin, bool prevent)
    {
        if (string.IsNullOrEmpty(origin)) return;
        var e = GetOrCreate(origin);
        if (e.PreventAutoSleep == prevent) return;
        e.PreventAutoSleep = prevent;
        Prune(e);
        Touch();
    }

    /// <summary>このサイトのページの本文を、本文検索用に保存しない（true）／する（false）</summary>
    public static void SetNoTextIndex(string origin, bool exclude)
    {
        if (string.IsNullOrEmpty(origin)) return;
        var e = GetOrCreate(origin);
        if (e.NoTextIndex == exclude) return;
        e.NoTextIndex = exclude;
        Prune(e);
        Touch();
    }

    /// <summary>そのサイトの設定をすべて消す</summary>
    public static void Remove(string origin)
    {
        if (Items.Remove(origin)) Touch();
    }

    /// <summary>すべてのサイトの設定を消す（すぐ書き込む）</summary>
    public static void ClearAll()
    {
        Items.Clear();
        Writer.Now();
        Changed?.Invoke();
    }

    /// <summary>拡大率だけを全サイトぶん「既定」に戻す。権限・ポップアップ・広告の設定は残す。戻したサイトの数を返す</summary>
    public static int ClearAllZoom()
    {
        int n = 0;
        foreach (var e in Items.Values.ToList())
        {
            if (e.Zoom <= 0) continue;
            e.Zoom = 0;
            Prune(e);
            n++;
        }
        if (n > 0) Touch();
        return n;
    }

    /// <summary>権限（許可・ブロック）だけを全サイトぶん忘れさせる。ポップアップ・広告・拡大率は残す</summary>
    public static void ClearPermissions()
    {
        foreach (var e in Items.Values.ToList())
        {
            e.Permissions.Clear();
            Prune(e);
        }
        Touch();
    }
}
