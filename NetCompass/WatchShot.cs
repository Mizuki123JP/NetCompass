using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>
/// ウォッチの変化を知らせるときに添付する、監視している要素のスクリーンショットを撮る（「ウォッチの通知先の設定」でオンにしたときだけ）。
///  ・確認用の WebView2 で、文字を取り出した直後のページから、要素の範囲だけを JPEG で切り出す（DevTools の Page.captureScreenshot）
///  ・ページ全体を監視しているときは、ページの先頭から MaxHeight までを撮る
///  ・撮れなかったときは null を返し、理由を error に入れる。例外は外に出さない（文字の通知は、画像が無くても必ず送るため）
/// </summary>
public static class WatchShot
{
    /// <summary>添付できる画像の大きさの上限（Discord の Webhook の上限より小さくしておく）</summary>
    public const int MaxBytes = 7 * 1024 * 1024;
    private const int MaxWidth = 1600, MaxHeight = 4000;

    private static string Q(string s) => JsonSerializer.Serialize(s);

    private static string RectJs(string selector) =>
        "(function(s){try{var e=document.querySelector(s);if(!e)return null;var de=document.documentElement;"
        + "if(s==='body'){return {x:0,y:0,w:Math.max(de.clientWidth,1),h:Math.max(Math.min(de.scrollHeight," + MaxHeight + "),1)};}"
        + "try{e.scrollIntoView({block:'nearest',inline:'nearest'});}catch(x){}"
        + "var r=e.getBoundingClientRect();return {x:r.left+(window.scrollX||0),y:r.top+(window.scrollY||0),w:r.width,h:r.height};"
        + "}catch(x){return null;}})(" + Q(selector) + ");";

    /// <summary>要素のスクリーンショット（JPEG）を撮る。撮れなかったときは null（error に理由）</summary>
    public static async Task<(byte[]? Image, string Error)> CaptureAsync(CoreWebView2 core, string selector)
    {
        try
        {
            var work = CaptureCoreAsync(core, selector);
            var done = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(15)));
            if (done != work)
            {
                _ = work.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                return (null, "時間内に撮れませんでした");
            }
            return await work;
        }
        catch (Exception ex)
        {
            Program.LogIgnored("WatchShot.CaptureAsync", ex);
            return (null, "撮れませんでした");
        }
    }

    private static async Task<(byte[]? Image, string Error)> CaptureCoreAsync(CoreWebView2 core, string selector)
    {
        // 画像の読み込みを少し待つ（文字が落ち着いた時点では、画像がまだ描かれていないことがある）
        await Task.Delay(800);
        var json = await core.ExecuteScriptAsync(RectJs(selector));
        if (string.IsNullOrEmpty(json) || json == "null") return (null, "監視している場所が見つかりませんでした");
        double x, y, w, h;
        using (var doc = JsonDocument.Parse(json))
        {
            var r = doc.RootElement;
            x = r.GetProperty("x").GetDouble(); y = r.GetProperty("y").GetDouble();
            w = r.GetProperty("w").GetDouble(); h = r.GetProperty("h").GetDouble();
        }
        if (double.IsNaN(w) || double.IsNaN(h) || w < 2 || h < 2) return (null, "監視している場所が画面に表示されていません");
        x = Math.Max(0, x); y = Math.Max(0, y);
        w = Math.Min(w, MaxWidth); h = Math.Min(h, MaxHeight);

        var args = JsonSerializer.Serialize(new
        {
            format = "jpeg",
            quality = 80,
            captureBeyondViewport = true,
            clip = new { x, y, width = w, height = h, scale = 1 },
        });
        var res = await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", args);
        using var rd = JsonDocument.Parse(res);
        if (!rd.RootElement.TryGetProperty("data", out var data) || data.GetString() is not { Length: > 0 } b64)
            return (null, "撮れませんでした");
        var bytes = Convert.FromBase64String(b64);
        if (bytes.Length > MaxBytes) return (null, "画像が大きすぎるため添付しませんでした");
        return (bytes, "");
    }
}

/// <summary>スクリーンショットを撮った結果。Image が null のときは撮れなかった（Error に理由）</summary>
public sealed record WatchShotResult(byte[]? Image, string Error);
