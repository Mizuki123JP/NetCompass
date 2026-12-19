using System.Windows.Input;

namespace NetCompass;

/// <summary>ショートカット キーの割り当てを変えたもの（settings.json に保存）。Id はクイックコマンドの識別子（「ファイル › 新しいタブ」など）</summary>
public class KeyBindingEntry
{
    /// <summary>割り当てたキー（「 / 」区切りで複数。空 = 割り当てなし）</summary>
    public string Keys { get; set; } = "";
    /// <summary>変える前の、もとのキー（もとのキーを無効にするために控える）</summary>
    public string Default { get; set; } = "";
}

/// <summary>
/// ショートカット キーのカスタマイズ（v1.8.3）。
/// 対象のコマンドは、クイックコマンドの一覧（メニューバーをたどって作るもの）そのもの。
/// メニューに機能を足せば、ここは何も直さなくても、自動で割り当ての対象になる。
/// </summary>
public static class KeyBindingStore
{
    public const string Separator = " / ";

    private static Dictionary<string, string>? _custom;      // キー → コマンドの Id（もとのキーと違う、新しく割り当てたものだけ）
    private static HashSet<string>? _suppressed;             // 割り当てを変えたため、もとの動作を止めるキー

    private static Dictionary<string, KeyBindingEntry> Data => App.Settings.Data.KeyBindings;

    public static bool HasAny => Data.Count > 0;

    /// <summary>設定を変えたら呼ぶ（引き当て用の表を作り直す）</summary>
    public static void Invalidate() { _custom = null; _suppressed = null; }

    /// <summary>そのコマンドに、いま有効なキー（変えていなければ、もとのキー）</summary>
    public static string Effective(string id, string defaultKeys)
        => id.Length > 0 && Data.TryGetValue(id, out var b) ? b.Keys : defaultKeys;

    public static bool IsCustomized(string id) => id.Length > 0 && Data.ContainsKey(id);

    public static void Set(string id, string keys, string defaultKeys)
    {
        keys = NormalizeList(keys);
        defaultKeys = NormalizeList(defaultKeys);
        if (keys == defaultKeys) Data.Remove(id);
        else Data[id] = new KeyBindingEntry { Keys = keys, Default = defaultKeys };
        Invalidate();
    }

    public static void Reset(string id) { Data.Remove(id); Invalidate(); }
    public static void ResetAll() { Data.Clear(); Invalidate(); }

    /// <summary>新しく割り当てたキーなら、そのコマンドの Id を返す</summary>
    public static string? FindCustom(string gesture)
    {
        Build();
        return _custom!.TryGetValue(gesture, out var id) ? id : null;
    }

    /// <summary>もとの動作を止めるキーか（別のキーに変えたコマンドの、もとのキー）</summary>
    public static bool IsSuppressed(string gesture)
    {
        Build();
        return _suppressed!.Contains(gesture);
    }

    private static void Build()
    {
        if (_custom != null && _suppressed != null) return;
        var custom = new Dictionary<string, string>(StringComparer.Ordinal);
        var defaults = new HashSet<string>(StringComparer.Ordinal);
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, b) in Data)
        {
            var def = Split(b.Default);
            foreach (var g in Split(b.Keys))
            {
                if (def.Contains(g)) kept.Add(g);          // もとのキーのまま残したもの → これまでの処理にまかせる
                else custom.TryAdd(g, id);
            }
            foreach (var g in def) defaults.Add(g);
        }
        // Esc は、検索バーを閉じる・全画面を終えるなど、いろいろな場面で使うので止めない
        defaults.RemoveWhere(g => kept.Contains(g) || custom.ContainsKey(g) || g == "Esc");
        _custom = custom;
        _suppressed = defaults;
    }

    // ───────── キーの表記 ─────────

    public static List<string> Split(string? list)
        => (list ?? "").Split(Separator, StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize).Where(x => x.Length > 0).Distinct().ToList();

    public static string NormalizeList(string? list) => string.Join(Separator, Split(list));

    /// <summary>「Shift+Ctrl+n」→「Ctrl+Shift+N」のように、表記をそろえる</summary>
    public static string Normalize(string s)
    {
        s = (s ?? "").Trim();
        bool ctrl = false, shift = false, alt = false;
        while (true)
        {
            if (s.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase) && s.Length > 5) { ctrl = true; s = s[5..]; }
            else if (s.StartsWith("Shift+", StringComparison.OrdinalIgnoreCase) && s.Length > 6) { shift = true; s = s[6..]; }
            else if (s.StartsWith("Alt+", StringComparison.OrdinalIgnoreCase) && s.Length > 4) { alt = true; s = s[4..]; }
            else break;
        }
        if (s.Length == 0) return "";
        if (s.Length == 1) s = s.ToUpperInvariant();
        return Compose(ctrl, shift, alt, s);
    }

    private static string Compose(bool ctrl, bool shift, bool alt, string key)
        => (ctrl ? "Ctrl+" : "") + (shift ? "Shift+" : "") + (alt ? "Alt+" : "") + key;

    /// <summary>キー入力から表記を作る。修飾キーだけのときは null</summary>
    public static string? FromKeyEvent(KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key,
        };
        var name = KeyName(key);
        if (name == null) return null;
        var m = Keyboard.Modifiers;
        return Compose(m.HasFlag(ModifierKeys.Control), m.HasFlag(ModifierKeys.Shift), m.HasFlag(ModifierKeys.Alt), name);
    }

    /// <summary>割り当てられるキーか。文字の入力をじゃましないよう、Ctrl か Alt を含むもの、ファンクションキー、Shift+Esc だけ</summary>
    public static string? Validate(string gesture)
    {
        if (gesture == "Alt+F4") return "Alt+F4 はウィンドウを閉じるキーなので、割り当てられません。";
        bool mod = gesture.StartsWith("Ctrl+") || gesture.Contains("Alt+");
        var key = gesture.Split('+').Last();
        if (gesture.EndsWith("++")) key = "+";
        bool fkey = key.Length >= 2 && key[0] == 'F' && int.TryParse(key[1..], out _);
        if (mod || fkey || gesture == "Shift+Esc") return null;
        return "文字の入力と重ならないよう、Ctrl か Alt と組み合わせてください（F1〜F12 などのファンクションキーは単独でも割り当てられます）。";
    }

    private static string? KeyName(Key k)
    {
        if (k is >= Key.A and <= Key.Z) return k.ToString();
        if (k is >= Key.D0 and <= Key.D9) return ((char)('0' + (k - Key.D0))).ToString();
        if (k is >= Key.NumPad0 and <= Key.NumPad9) return "Num" + (k - Key.NumPad0);
        if (k is >= Key.F1 and <= Key.F24) return k.ToString();
        return k switch
        {
            Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
                or Key.LWin or Key.RWin or Key.None or Key.ImeProcessed or Key.System or Key.ImeConvert or Key.ImeNonConvert
                or Key.DbeAlphanumeric or Key.DbeKatakana or Key.DbeHiragana or Key.DbeSbcsChar or Key.DbeDbcsChar or Key.KanjiMode
                or Key.Capital or Key.NumLock or Key.Scroll => null,
            Key.Escape => "Esc",
            Key.Delete => "Delete",
            Key.Back => "Backspace",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Left => "←",
            Key.Right => "→",
            Key.Up => "↑",
            Key.Down => "↓",
            Key.Tab => "Tab",
            Key.Enter => "Enter",
            Key.Space => "Space",
            Key.OemPlus => "+",
            Key.OemMinus => "-",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.Oem1 => ":",
            Key.OemOpenBrackets => "@",
            Key.Oem6 => "[",
            Key.Oem5 => "]",
            Key.OemQuotes => "^",
            Key.OemBackslash => "\\",
            Key.Add => "Num+",
            Key.Subtract => "Num-",
            Key.Multiply => "Num*",
            Key.Divide => "Num/",
            Key.Decimal => "Num.",
            _ => k.ToString(),
        };
    }
}
