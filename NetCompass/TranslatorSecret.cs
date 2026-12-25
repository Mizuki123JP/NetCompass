using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace NetCompass;

/// <summary>
/// 翻訳サービスのAPIキーの保管庫。Windows DPAPI（このWindowsユーザーだけが復号できる）で暗号化して、
/// settings.json とは別のファイル（translator.key）に保存する。平文のキーはファイルにもログにも残さない。
/// </summary>
public static class TranslatorSecret
{
    // サービスごとに別のファイル（切り替えても、それぞれのキーは残る）
    private static string PathName => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetCompass", FileNameFor(App.Settings.Data.TranslatorEngine));
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NetCompass.Translator.v1");

    public static string FileNameFor(string engine) => engine switch { "deepl" => "translator_deepl.key", "gas" => "translator_gas.key", _ => "translator.key" };

    public static bool Exists => File.Exists(PathName);

    /// <summary>保存済みのキー（無い・復号できないときは null）。呼ぶたびに読むので、長くメモリに持たないこと</summary>
    public static string? Load()
    {
        try
        {
            if (!File.Exists(PathName)) return null;
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(PathName), Entropy, DataProtectionScope.CurrentUser);
            try { var s = Encoding.UTF8.GetString(plain).Trim(); return s.Length == 0 ? null : s; }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
        catch (Exception ex) { Program.LogIgnored("TranslatorSecret.Load", ex); return null; }   // 例外の内容にキーは含まれない
    }

    /// <summary>キーを暗号化して保存する。空なら削除。成功したら true</summary>
    public static bool Save(string? key)
    {
        try
        {
            key = key?.Trim();
            if (string.IsNullOrEmpty(key)) { Delete(); return true; }
            var plain = Encoding.UTF8.GetBytes(key);
            try
            {
                var enc = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
                var tmp = PathName + ".tmp";
                File.WriteAllBytes(tmp, enc);
                File.Move(tmp, PathName, true);
            }
            finally { Array.Clear(plain, 0, plain.Length); }
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("TranslatorSecret.Save", ex); return false; }
    }

    public static void Delete()
    {
        try { if (File.Exists(PathName)) File.Delete(PathName); }
        catch (Exception ex) { Program.LogIgnored("TranslatorSecret.Delete", ex); }
    }
}
