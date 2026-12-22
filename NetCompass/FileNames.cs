using System.IO;
using System.Text;

namespace NetCompass;

/// <summary>
/// ファイル名として使えない文字や、Windows で作れない名前を避ける。保存の既定名・ショートカット名・スクリプト名など、
/// 名前を作る所で共通に使う（場所ごとに書くと、予約名や末尾のピリオドの対策が抜ける所が出る）。
///  ・使えない文字（Path.GetInvalidFileNameChars）は replacement に置き換える（空文字なら取り除く）
///  ・前後の空白と、末尾のピリオド・空白を取り除く（Windows ではファイル名の末尾に付けられない）
///  ・CON / NUL / COM1 などの予約名は、拡張子が付いてもデバイスとして扱われて保存に失敗するので、先頭に「_」を付けて避ける
/// </summary>
internal static class FileNames
{
    public static string Clean(string? name, string replacement = "_")
    {
        // 拡張子を偽装できる並び替えの制御文字は、置き換えずに取り除く
        var s = string.Concat((name ?? "").Where(c => !UrlHelper.IsBidiControl(c)));
        var invalid = Path.GetInvalidFileNameChars();
        if (s.IndexOfAny(invalid) >= 0)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                if (Array.IndexOf(invalid, c) >= 0) sb.Append(replacement);
                else sb.Append(c);
            }
            s = sb.ToString();
        }
        return AvoidReserved(s.Trim().TrimEnd('.', ' '));
    }

    /// <summary>Windows の予約名（CON・NUL・COM1 など。拡張子が付いていても同じ）なら、先頭に「_」を付ける</summary>
    public static string AvoidReserved(string name)
    {
        if (name.Length == 0) return name;
        int dot = name.IndexOf('.');
        var stem = (dot >= 0 ? name[..dot] : name).Trim();
        return DataBackup.ReservedNames.Contains(stem) ? "_" + name : name;
    }
}
