using System.Diagnostics;
using Microsoft.Win32;

namespace NetCompass;

/// <summary>
/// 「既定のブラウザー」の候補として Windows に登録する（HKCU だけに書くので管理者権限は不要）。
/// Windows 10/11 は、プログラムから既定にすることを禁止しているため、
/// 登録後に開く「既定のアプリ」画面で NetCompass を選んでもらう
/// </summary>
public static class DefaultBrowser
{
    private const string AppKey = @"Software\Clients\StartMenuInternet\NetCompass";
    private const string HtmlProgId = "NetCompassHTML";
    private const string UrlProgId = "NetCompassURL";
    private const string PdfProgId = "NetCompassPDF";
    private const string SvgProgId = "NetCompassSVG";
    private const string ImageProgId = "NetCompassImage";
    private const string XmlProgId = "NetCompassXML";

    /// <summary>
    /// 既定のアプリの候補にする拡張子と、その開き方（ProgID）。
    /// Chrome / Edge / Firefox が「既定のアプリ」に登録できる拡張子に合わせている
    /// </summary>
    private static readonly (string Ext, string ProgId)[] FileTypes =
    {
        (".htm", HtmlProgId), (".html", HtmlProgId), (".shtml", HtmlProgId), (".xht", HtmlProgId), (".xhtml", HtmlProgId),
        (".pdf", PdfProgId),
        (".svg", SvgProgId),
        (".webp", ImageProgId), (".avif", ImageProgId),
        (".xml", XmlProgId),
    };

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    public static void Register()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("実行ファイルの場所を取得できません");
        string open = $"\"{exe}\" \"%1\"";

        // ファイル(.html など)とURL(http/https)を開くときの「開き方」
        WriteProgId(HtmlProgId, "NetCompass HTML Document", exe, open, isUrl: false);
        WriteProgId(PdfProgId, "NetCompass PDF Document", exe, open, isUrl: false);
        WriteProgId(SvgProgId, "NetCompass SVG Document", exe, open, isUrl: false);
        WriteProgId(ImageProgId, "NetCompass Image", exe, open, isUrl: false);
        WriteProgId(XmlProgId, "NetCompass XML Document", exe, open, isUrl: false);
        WriteProgId(UrlProgId, "NetCompass URL", exe, open, isUrl: true);

        // 各拡張子の「このアプリで開く」の一覧にも NetCompass が出るようにする（既存の関連付けは変えない）
        foreach (var (ext, progId) in FileTypes)
        {
            try
            {
                using var ow = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids");
                ow.SetValue(progId, Array.Empty<byte>(), RegistryValueKind.None);
            }
            catch (Exception ex) { Program.LogIgnored("DefaultBrowser.OpenWithProgids", ex); }
        }

        using (var app = Registry.CurrentUser.CreateSubKey(AppKey))
        {
            app.SetValue("", "NetCompass");
            using (var ic = app.CreateSubKey("DefaultIcon")) ic.SetValue("", $"\"{exe}\",0");
            using (var cmd = app.CreateSubKey(@"shell\open\command")) cmd.SetValue("", $"\"{exe}\"");

            using var cap = app.CreateSubKey("Capabilities");
            cap.SetValue("ApplicationName", "NetCompass");
            cap.SetValue("ApplicationDescription", "NetCompass - レトロな見た目の Chromium ブラウザー");
            cap.SetValue("ApplicationIcon", $"\"{exe}\",0");
            using (var fa = cap.CreateSubKey("FileAssociations"))
                foreach (var (ext, progId) in FileTypes) fa.SetValue(ext, progId);
            using (var ua = cap.CreateSubKey("URLAssociations"))
                foreach (var scheme in new[] { "http", "https" }) ua.SetValue(scheme, UrlProgId);
        }

        using var reg = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
        reg.SetValue("NetCompass", AppKey + @"\Capabilities");

        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);   // SHCNE_ASSOCCHANGED：関連付けの変更を Windows に知らせる
    }

    private static void WriteProgId(string id, string name, string exe, string openCommand, bool isUrl)
    {
        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + id);
        k.SetValue("", name);
        if (isUrl) k.SetValue("URL Protocol", "");
        using (var ic = k.CreateSubKey("DefaultIcon")) ic.SetValue("", $"\"{exe}\",0");
        using (var cmd = k.CreateSubKey(@"shell\open\command")) cmd.SetValue("", openCommand);
    }

    /// <summary>Windows の「既定のアプリ」設定画面を開く</summary>
    public static void OpenSystemSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
        catch (Exception ignoredEx1) { Program.LogIgnored("DefaultBrowser.OpenSystemSettings", ignoredEx1); }
    }
}
