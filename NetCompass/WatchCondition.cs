using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>ウォッチの「通知する条件」。満たしていない状態から、満たした状態に変わったときだけ通知する</summary>
public static class WatchCondition
{
    public const string Any = "";
    public const string AtMost = "atmost";
    public const string AtLeast = "atleast";
    public const string Range = "range";
    public const string DropPercent = "droppercent";
    public const string Appears = "appears";
    public const string Disappears = "disappears";

    public static bool IsNumeric(string type) => type is AtMost or AtLeast or Range or DropPercent;

    // 既存呼び出しとの互換用
    public static bool ShouldNotify(string type, string value, string? before, string after) =>
        ShouldNotify(type, value, "", before, after);

    /// <summary>値が変化したときに通知条件を満たしたか。数値を必要とする新条件は、前後とも数値を取得できた場合だけ判定する</summary>
    public static bool ShouldNotify(string type, string value, string value2, string? before, string after)
    {
        if (type == DropPercent) return IsDropPercentReached(value, before, after);
        if (type == Range)
        {
            if (before == null || !TryRange(value, value2, before, out var wasInRange)
                || !TryRange(value, value2, after, out var isInRange)) return false;
            return !wasInRange && isInRange;
        }
        if (type is AtMost or AtLeast)
            return !IsMet(type, value, before ?? "") && IsMet(type, value, after);
        if (type is Appears or Disappears)
            return !IsMet(type, value, before ?? "") && IsMet(type, value, after);
        return true;
    }

    private static bool IsMet(string type, string value, string text)
    {
        if (type is AtMost or AtLeast)
        {
            if (!TryParseNumber(value, out var limit) || !TryParseNumber(text, out var n)) return false;
            return type == AtMost ? n <= limit : n >= limit;
        }
        bool has = Normalize(text).Contains(Normalize(value), StringComparison.OrdinalIgnoreCase);
        return type == Appears ? has : !has;
    }

    private static bool TryRange(string minText, string maxText, string currentText, out bool inRange)
    {
        inRange = false;
        if (!TryParseNumber(minText, out var min) || !TryParseNumber(maxText, out var max)
            || min > max || !TryParseNumber(currentText, out var current)) return false;
        inRange = current >= min && current <= max;
        return true;
    }

    private static bool IsDropPercentReached(string thresholdText, string? before, string after)
    {
        if (before == null || !TryParseNumber(thresholdText, out var threshold) || threshold <= 0
            || !TryParseNumber(before, out var previous) || previous <= 0
            || !TryParseNumber(after, out var current) || current < 0 || current >= previous) return false;

        // double で比率を計算し、decimal の中間演算でのオーバーフローを避ける。
        double p = (double)previous;
        double c = (double)current;
        double limit = (double)threshold;
        if (!double.IsFinite(p) || !double.IsFinite(c) || !double.IsFinite(limit) || p <= 0 || limit <= 0) return false;
        double drop = ((p - c) / p) * 100.0;
        return double.IsFinite(drop) && drop >= limit;
    }

    /// <summary>文字から数値を1つ取り出す。金額の表記（¥・$・円）があれば優先し、無ければ最初の数値</summary>
    public static bool TryParseNumber(string text, out decimal number)
    {
        var s = Regex.Replace(Normalize(text), @"(?<=\d),(?=\d{3})", "");
        s = Regex.Replace(s, @"([0-9]{1,9}(?:\.[0-9]{1,4})?)万([0-9]{0,4})", m =>   // 「\d」だと、アラビア数字などで decimal.Parse・int.Parse が例外になる
            (decimal.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 10000
             + (m.Groups[2].Length > 0 ? int.Parse(m.Groups[2].Value) : 0)).ToString("0.####", CultureInfo.InvariantCulture));
        const string num = @"(?<![\d.])-?\d+(?:\.\d+)?";
        var money = Regex.Match(s, @"[¥$]\s*(?<n>" + num + @")|(?<n>" + num + @")\s*円");
        var found = money.Success ? money.Groups["n"].Value : Regex.Match(s, num).Value;
        return decimal.TryParse(found, NumberStyles.Number, CultureInfo.InvariantCulture, out number);
    }

    // 全角と半角の違いをそろえる（文字が途中で切れているときは、そのまま使う）
    private static string Normalize(string s)
    {
        try { return s.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return s; }
    }

    public static string Describe(string type, string value, string value2 = "") => type switch
    {
        AtMost => $"{value} 以下",
        AtLeast => $"{value} 以上",
        Range => $"{value}〜{value2} の範囲内",
        DropPercent => $"前回から {value}%以上下落",
        Appears => $"「{value}」が現れたら",
        Disappears => $"「{value}」が消えたら",
        _ => "変化したら",
    };
}
