using System.IO;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// WebView2 の通常プロファイルに残るデータの削除。終了中や Stealth ウィンドウだけのときは、その場で消せないので、
/// 消す種類を書き残して、次に通常のプロファイルが使えるときに消す
/// </summary>
internal static class WebViewCleanup
{
    private static readonly string Marker = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "clear-webview-data.flag");

    private static CoreWebView2BrowsingDataKinds Pending()
    {
        try { return File.Exists(Marker) && long.TryParse(File.ReadAllText(Marker), out var v) ? (CoreWebView2BrowsingDataKinds)v : 0; }
        catch (Exception ex) { Program.LogIgnored("WebViewCleanup.Read", ex); return 0; }
    }

    private static void Write(CoreWebView2BrowsingDataKinds kinds)
    {
        try
        {
            if (kinds == 0) { File.Delete(Marker); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(Marker)!);
            File.WriteAllText(Marker, ((long)kinds).ToString());
        }
        catch (Exception ex) { Program.LogIgnored("WebViewCleanup.Write", ex); }
    }

    /// <summary>あとで消すものとして書き残す</summary>
    public static void Defer(CoreWebView2BrowsingDataKinds kinds) => Write(Pending() | kinds);

    /// <summary>閲覧履歴を消す。いま消せなければ、書き残したままになる</summary>
    public static void RequestHistoryClear()
    {
        Defer(CoreWebView2BrowsingDataKinds.BrowsingHistory);
        AsyncHandler.Run(() => ClearPendingAsync(MainWindow.NormalProfileCore()), "WebViewCleanup.Clear");
    }

    /// <summary>core は通常（Stealth でない）プロファイルのもの。null なら何もしない</summary>
    public static async Task ClearPendingAsync(CoreWebView2? core)
    {
        var kinds = Pending();
        if (core == null || kinds == 0) return;
        try
        {
            if ((kinds & CoreWebView2BrowsingDataKinds.Cookies) != 0) LoginDiag.Note("予約されていた削除で、Cookie を削除します");
            await core.Profile.ClearBrowsingDataAsync(kinds);
            Write(Pending() & ~kinds);   // 消している間に足されたものは残す
        }
        catch (Exception ex) { Program.LogIgnored("WebViewCleanup.Clear", ex); }
    }
}
