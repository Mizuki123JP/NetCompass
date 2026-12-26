using System.Reflection;
using System.Text.Json;

namespace NetCompass;

// 環境設定を開いたまま、ほかの場所（メニューなど）で変えた値を、OK・「適用」で元に戻さない（v1.10.9）。
// 「開いた後にほかで変わった」かつ「この画面では変えていない」項目は、ほかで変えた値を残す
public partial class SettingsWindow
{
    private Dictionary<PropertyInfo, string> _shown = new();   // この画面の表示のもとになっている値

    private static Dictionary<PropertyInfo, string> Snapshot(SettingsData d)
        => typeof(SettingsData).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0)
            .ToDictionary(p => p, p => JsonSerializer.Serialize(p.GetValue(d), p.PropertyType));

    /// <summary>画面の値を書き込んだ後に呼ぶ。current は、書き込む直前の値</summary>
    private void KeepExternalChanges(SettingsData d, Dictionary<PropertyInfo, string> current)
    {
        foreach (var (p, written) in Snapshot(d))
        {
            bool external = current[p] != _shown[p];
            if (external && written == _shown[p])
                p.SetValue(d, JsonSerializer.Deserialize(current[p], p.PropertyType));   // 表示は古いままなので _shown は変えない
            else _shown[p] = written;
        }
    }
}
