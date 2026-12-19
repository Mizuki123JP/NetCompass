using System.Globalization;
using System.Text;

namespace NetCompass;

/// <summary>
/// アドレスバー・検索バーに入力した簡単な数式（例: 3.5*12、120/4、(1+2)*3）を計算する。
///  ・使えるもの: 数字・小数点・+ - * /（× ÷ ・ x も可）・括弧・空白。全角の数字や記号も受け付ける
///  ・演算子を1つ以上含むときだけ数式とみなす（「120」だけ、「1.2.3」、URL や普通の言葉は計算しない＝通常の検索に影響しない）
///  ・decimal で計算する（0.1+0.2 が 0.3 になるように）。0 で割る・桁あふれ・書き方の誤りは「数式ではない」とする
/// </summary>
public static class Calculator
{
    private const int MaxLength = 200;

    /// <summary>数式なら計算して、表示用の式と結果（コピーする文字）を返す</summary>
    public static bool TryEvaluate(string? input, out string expression, out string result)
    {
        expression = ""; result = "";
        if (!Prepare(input, out var s)) return false;
        try
        {
            var p = new Parser(s);
            var v = p.ParseExpr();
            p.SkipSpaces();
            if (!p.AtEnd) return false;
            expression = s;
            result = Format(v);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or DivideByZeroException) { return false; }
    }

    /// <summary>まだ計算はできないが、数式を打ちかけている最中かどうか（例: 「30x」）。結果が出る前でも候補に出すために使う</summary>
    public static bool LooksLikeFormula(string? input) => Prepare(input, out _);

    /// <summary>数式として計算できる形か。できるなら、計算に使う式（全角や × ÷ を直したもの）を返す</summary>
    private static bool Prepare(string? input, out string expression)
    {
        expression = "";
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = Normalize(input.Trim());
        if (s == null || s.Length == 0 || s.Length > MaxLength) return false;
        if (s.EndsWith('=')) s = s[..^1].TrimEnd();
        // 演算子が無いもの（ただの数字）や、数字が無いものは計算しない。先頭の「-5」だけも計算しない
        var body = s.TrimStart('-', '+', ' ');
        if (!s.Any(char.IsAsciiDigit) || body.IndexOfAny(new[] { '+', '-', '*', '/' }) < 0) return false;
        expression = s;
        return true;
    }

    /// <summary>全角や × ÷ を半角の演算子にそろえる。使えない文字があれば null</summary>
    private static string? Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c0 in s)
        {
            char c = c0 >= '！' && c0 <= '～' ? (char)(c0 - 0xFEE0) : c0;   // 全角英数記号 → 半角
            switch (c)
            {
                case '×': case 'x': case 'X': case '＊': c = '*'; break;
                case '÷': c = '/'; break;
                case '−': case '–': case 'ー': c = '-'; break;
                case '　': case '\t': c = ' '; break;
                case '．': case '。': c = '.'; break;
            }
            if (char.IsAsciiDigit(c) || c is '.' or '+' or '-' or '*' or '/' or '(' or ')' or ' ' or '=' || c == ',') sb.Append(c);
            else return null;
        }
        // 3桁区切りのカンマ（1,200）は取り除く
        return sb.ToString().Replace(",", "");
    }

    /// <summary>結果を、余分な 0 の無い普通の数字にする（指数表記にはしない）</summary>
    public static string Format(decimal v)
    {
        v = Math.Round(v, 10, MidpointRounding.AwayFromZero);
        var t = v.ToString("0.##########", CultureInfo.InvariantCulture);
        return t == "-0" ? "0" : t;
    }

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;
        private int _depth;
        public Parser(string s) { _s = s; }
        public bool AtEnd => _i >= _s.Length;
        public void SkipSpaces() { while (_i < _s.Length && _s[_i] == ' ') _i++; }
        private char Peek() { SkipSpaces(); return _i < _s.Length ? _s[_i] : '\0'; }

        // expr := term (('+'|'-') term)*
        public decimal ParseExpr()
        {
            var v = ParseTerm();
            while (true)
            {
                var c = Peek();
                if (c == '+') { _i++; v = checked(v + ParseTerm()); }
                else if (c == '-') { _i++; v = checked(v - ParseTerm()); }
                else return v;
            }
        }

        // term := factor (('*'|'/') factor)*
        private decimal ParseTerm()
        {
            var v = ParseFactor();
            while (true)
            {
                var c = Peek();
                if (c == '*') { _i++; v = checked(v * ParseFactor()); }
                else if (c == '/')
                {
                    _i++;
                    var d = ParseFactor();
                    if (d == 0) throw new DivideByZeroException();
                    v = v / d;
                }
                else return v;
            }
        }

        // factor := ('+'|'-') factor | '(' expr ')' | number
        private decimal ParseFactor()
        {
            var c = Peek();
            if (c == '-') { _i++; return -ParseFactor(); }
            if (c == '+') { _i++; return ParseFactor(); }
            if (c == '(')
            {
                if (++_depth > 50) throw new FormatException();
                _i++;
                var v = ParseExpr();
                if (Peek() != ')') throw new FormatException();
                _i++;
                _depth--;
                return v;
            }
            int start = _i;
            bool dot = false;
            while (_i < _s.Length && (char.IsAsciiDigit(_s[_i]) || _s[_i] == '.'))
            {
                if (_s[_i] == '.') { if (dot) throw new FormatException(); dot = true; }
                _i++;
            }
            var num = _s[start.._i];
            if (num.Length == 0 || num == ".") throw new FormatException();
            return decimal.Parse(num, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }
    }
}
