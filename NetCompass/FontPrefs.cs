using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;

namespace NetCompass;

/// <summary>
/// ページの規定フォント（標準・Serif・Sans Serif・固定幅・数式）。
/// WebView2 の設定ファイル（Preferences）の webkit.webprefs.fonts に、WebView2 を起動する前に書き込む。
/// 実行中は書き換えず、設定の変更は再起動後に反映される。空欄の項目は、標準のままにする
/// </summary>
internal static class FontPrefs
{
    // 書き込む文字体系: Zyyy = すべての言語の共通（Chrome の設定画面と同じ）／Jpan = 日本語
    // （日本語ページには日本語用の既定値が先に使われるため、そちらにも書く）
    private static readonly string[] Scripts = { "Zyyy", "Jpan" };

    /// <summary>フォント名として使える形に整える（前後の空白・制御文字・長すぎる文字を取り除く）</summary>
    internal static string Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var sb = new StringBuilder();
        foreach (var c in name.Trim())
            if (!char.IsControl(c)) sb.Append(c);
        var t = sb.ToString().Trim();
        return t.Length > 100 ? t.Substring(0, 100).Trim() : t;
    }

    private static List<string>? _installed;

    /// <summary>インストールされているフォントの名前（設定画面の候補。英語名があれば英語名、なければ表示言語の名前）</summary>
    internal static List<string> InstalledFonts()
    {
        if (_installed != null) return _installed;
        var set = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        try
        {
            var en = System.Windows.Markup.XmlLanguage.GetLanguage("en-us");
            foreach (var f in Fonts.SystemFontFamilies)
            {
                try
                {
                    string name = f.FamilyNames.TryGetValue(en, out var e) ? e : f.Source;
                    if (!string.IsNullOrWhiteSpace(name)) set.Add(name);
                }
                catch (Exception ex) { Program.LogIgnored("FontPrefs.InstalledFonts.Item", ex); }
            }
        }
        catch (Exception ex) { Program.LogIgnored("FontPrefs.InstalledFonts", ex); }
        return _installed = set.ToList();
    }

    /// <summary>設定のフォントを Preferences に書く（WebView2 を作る前に1回だけ呼ぶ。失敗しても起動は続ける）</summary>
    internal static void Apply(SettingsData cfg, string userDataDir)
    {
        try
        {
            var map = new (string Key, string Value)[]
            {
                ("standard", cfg.FontStandard), ("serif", cfg.FontSerif), ("sansserif", cfg.FontSansSerif),
                ("fixed", cfg.FontFixed), ("math", cfg.FontMath),
            };
            var dir = Path.Combine(userDataDir, "EBWebView", "Default");
            var path = Path.Combine(dir, "Preferences");
            bool anySet = map.Any(m => m.Value.Length > 0);
            if (!File.Exists(path) && !anySet) return;   // 何も指定がなく、ファイルもまだ無いなら、何もしない

            JsonObject root;
            if (File.Exists(path))
            {
                try { root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject ?? new JsonObject(); }
                catch (Exception ex) { Program.LogIgnored("FontPrefs.Apply.Parse", ex); return; }   // 壊れているファイルには触らない
            }
            else root = new JsonObject();

            var fonts = Child(Child(root, "webkit", anySet), "webprefs", anySet);
            fonts = Child(fonts, "fonts", anySet);
            bool changed = false;
            foreach (var (key, value) in map)
            {
                var kind = Child(fonts, key, value.Length > 0);
                if (kind == null) continue;
                foreach (var sc in Scripts)
                {
                    string? now = kind[sc] is JsonValue v && v.TryGetValue<string>(out var str) ? str : null;
                    if (value.Length > 0) { if (now != value) { kind[sc] = value; changed = true; } }
                    else if (now != null) { kind.Remove(sc); changed = true; }
                }
            }
            if (!changed) return;

            Directory.CreateDirectory(dir);
            var tmp = path + ".nc.tmp";
            File.WriteAllText(tmp, root.ToJsonString(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }
        catch (Exception ex) { Program.LogIgnored("FontPrefs.Apply", ex); }
    }

    private static JsonObject? Child(JsonObject? parent, string name, bool create)
    {
        if (parent == null) return null;
        if (parent[name] is JsonObject o) return o;
        if (!create) return null;
        var n = new JsonObject();
        parent[name] = n;
        return n;
    }
}
