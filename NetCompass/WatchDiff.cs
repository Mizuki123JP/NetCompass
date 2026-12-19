using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>
/// ウォッチの通知用に、前の値と今の値から「変わったところとその前後」だけを切り出す。
///  ・前から見て同じ部分と、後ろから見て同じ部分を取り除き、残った真ん中を「変わったところ」とする
///  ・英数字の途中で切れないよう、変わったところを単語の区切りまで広げる（例: 1,234 → 1,235 を「4 → 5」ではなく「1,234 → 1,235」と見せる）
///  ・変わったところが長いときは、前半と後半だけを残して真ん中を … にする
/// 変わったところは MarkStart / MarkEnd で囲んで返す（通知ではこの部分を太字にする）
/// </summary>
public static class WatchDiff
{
    /// <summary>変わったところの始まり・終わりの目印（私用領域の文字。値の中にあっても取り除く）</summary>
    public const char MarkStart = '\uE000';
    public const char MarkEnd = '\uE001';

    private const int Context = 70;        // 変わったところの前後に付ける文字数
    private const int MaxChanged = 160;    // 変わったところがこれより長いときは、前半と後半だけにする
    private const int MaxWordExpand = 30;  // 単語の区切りまで広げる上限

    /// <summary>前の値と今の値それぞれの「変わったところとその前後」を返す</summary>
    public static (string Before, string After) Excerpt(string? before, string? after)
    {
        var a = Clean(before);
        var b = Clean(after);
        if (a.Length == 0 || b.Length == 0)
            return (a.Length == 0 ? "(空)" : Head(a), b.Length == 0 ? "(空)" : Head(b));
        if (a == b) return (Head(a), Head(b));

        // 前から同じところ
        int max = Math.Min(a.Length, b.Length);
        int p = 0;
        while (p < max && a[p] == b[p]) p++;
        if (p > 0 && char.IsHighSurrogate(a[p - 1])) p--;   // 絵文字などの途中で切らない

        // 後ろから同じところ（前から同じところと重ならない範囲で）
        int s = 0, maxS = max - p;
        while (s < maxS && a[a.Length - 1 - s] == b[b.Length - 1 - s]) s++;
        if (s > 0 && char.IsLowSurrogate(a[a.Length - s])) s--;

        // 変わったところが英数字の途中から始まる・途中で終わるときは、単語の区切りまで広げる
        // （単語の頭や終わりでちょうど切れているときは、広げない）
        for (int n = 0; n < MaxWordExpand && WordAt(a, p - 1) && (WordAt(a, p) || WordAt(b, p)); n++) p--;
        for (int n = 0; n < MaxWordExpand && s > 0 && WordAt(a, a.Length - s)
                        && (WordAt(a, a.Length - s - 1) || WordAt(b, b.Length - s - 1)); n++) s--;

        var midA = a.Substring(p, a.Length - p - s);
        var midB = b.Substring(p, b.Length - p - s);
        var left = Left(a, p);
        var right = Right(a, s);
        return (left + MarkStart + Squeeze(midA) + MarkEnd + right,
                left + MarkStart + Squeeze(midB) + MarkEnd + right);
    }

    private static string Clean(string? s) =>
        (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ")
                 .Replace(MarkStart.ToString(), "").Replace(MarkEnd.ToString(), "").Trim();

    /// <summary>空白で区切られる文字（英数字・記号）か。日本語などの文字は、区切りがないので広げない</summary>
    private static bool IsWordChar(char c) => c < 0x2E80 && !char.IsWhiteSpace(c) && !char.IsControl(c);

    /// <summary>s の i 番目（範囲外なら false）が、単語の文字か</summary>
    private static bool WordAt(string s, int i) => i >= 0 && i < s.Length && IsWordChar(s[i]);

    /// <summary>全体の先頭だけ（変わったところが特定できないとき用）</summary>
    private static string Head(string s)
    {
        const int max = 200;
        if (s.Length <= max) return s;
        int n = max;
        if (char.IsHighSurrogate(s[n - 1])) n--;
        return s.Substring(0, n) + "…";
    }

    /// <summary>変わったところの直前の、共通の部分（末尾の Context 文字ぶん。len は、共通の先頭の長さ）</summary>
    private static string Left(string s, int len)
    {
        if (len <= 0) return "";
        int start = Math.Max(0, len - Context);
        if (start > 0 && start < len && char.IsLowSurrogate(s[start])) start++;
        if (start > 0)
        {
            // 英数字の単語の途中から始まるときは、次の単語の頭まで進める（単語が長すぎるときは、そのまま）
            int k = start;
            while (k < len && k - start < 12 && WordAt(s, k - 1) && WordAt(s, k)) k++;
            while (k < len && char.IsWhiteSpace(s[k])) k++;   // 先頭に空白を残さない
            if (k < len) start = k;
        }
        var t = s.Substring(start, len - start);
        return start > 0 ? "…" + t : t;
    }

    /// <summary>変わったところの直後の、共通の部分（先頭の Context 文字ぶん。len は、共通の末尾の長さ）</summary>
    private static string Right(string s, int len)
    {
        if (len <= 0) return "";
        int from = s.Length - len;
        int n = Math.Min(len, Context);
        if (n < len)
        {
            // 英数字の単語の途中で終わるときは、その単語の手前まで戻す（単語が長すぎるときは、そのまま）
            int k = n;
            while (k > 0 && n - k < 12 && WordAt(s, from + k - 1) && WordAt(s, from + k)) k--;
            if (k > 0) n = k;
        }
        if (n < len && n > 0 && char.IsHighSurrogate(s[from + n - 1])) n--;
        var t = s.Substring(from, n);
        return n < len ? t + "…" : t;
    }

    /// <summary>変わったところが長いときに、前半と後半だけ残す</summary>
    private static string Squeeze(string m)
    {
        if (m.Length <= MaxChanged) return m;
        int h = MaxChanged / 2;
        int t = MaxChanged - h;
        int headLen = h;
        if (char.IsHighSurrogate(m[headLen - 1])) headLen--;
        int tailStart = m.Length - t;
        if (char.IsLowSurrogate(m[tailStart])) tailStart++;
        return m.Substring(0, headLen) + "…" + m.Substring(tailStart);
    }

    // ───────── 以前の版が保存した「ページ全体」の値との照合 ─────────

    private static readonly Regex LegacyMarker = new(@"…\[全(\d+)文字 #([0-9a-f]+)\]$", RegexOptions.Compiled);

    /// <summary>
    /// 以前の版は、長いページ全体の値を「先頭の約2000文字＋全体の文字数とハッシュ」で保存していた。
    /// 保存できる文字数を増やしたため、更新した直後の確認で、同じ内容なのに値の形が違って「変化」と見えてしまう。
    /// 古い形式の値 oldText と、いまの値 newText が同じページ内容なら true（文字数とハッシュで照合する）
    /// </summary>
    public static bool IsSameAsLegacy(string? oldText, string? newText)
    {
        if (string.IsNullOrEmpty(oldText) || newText == null) return false;
        var m = LegacyMarker.Match(oldText);
        if (!m.Success) return false;

        // いまの値も長くて「文字数とハッシュ」の形なら、それどうしを比べる
        var n = LegacyMarker.Match(newText);
        if (n.Success) return n.Groups[1].Value == m.Groups[1].Value && n.Groups[2].Value == m.Groups[2].Value;

        // いまの値がページ全体の文字そのものなら、同じ計算（FNV-1a）でハッシュを求めて比べる
        if (!int.TryParse(m.Groups[1].Value, out var len) || len != newText.Length) return false;
        uint h = 2166136261;
        unchecked
        {
            foreach (var c in newText)
            {
                h ^= c;
                h *= 16777619;
            }
        }
        return h.ToString("x") == m.Groups[2].Value;
    }
}
