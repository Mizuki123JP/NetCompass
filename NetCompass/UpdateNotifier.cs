using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;

namespace NetCompass;

/// <summary>公式サイトのZIP／exe のリンクから更新情報を取得し、お知らせと更新処理で共有する</summary>
public static class UpdateNotifier
{
    public const string PageUrl = "https://netcompass.prefwakasa.jp/";
    private static readonly HttpClient Http = CreateHttp();
    private static bool _busy;

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("NetCompass/" + AboutWindow.AppVersion.TrimStart('v', 'V'));
        return h;
    }

    private static bool TryParseVersion(string? text, out Version v)
    {
        v = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text) || !Version.TryParse(text.Trim().TrimStart('v', 'V'), out var p)) return false;
        v = new Version(p.Major, p.Minor, Math.Max(p.Build, 0), Math.Max(p.Revision, 0));
        return true;
    }

    private static Version Current => TryParseVersion(AboutWindow.AppVersion, out var v) ? v : new Version(0, 0);

    /// <summary>トップページの NetCompass_vX.Y.Z.zip（または .exe）リンクから版とURLを取得する。同じ版に両方あるときは exe を選ぶ</summary>
    internal static async Task<(UpdateInfo? Info, string? Error)> FetchLatestAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var req = new HttpRequestMessage(HttpMethod.Get, PageUrl);
            req.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            using var res = await Http.SendAsync(req, cts.Token);
            res.EnsureSuccessStatusCode();
            if (res.RequestMessage?.RequestUri is not { } finalUri || !SameOfficialSite(finalUri))
                return (null, "公式サイト以外へ転送されたため、更新情報を使用できません。");
            const int MaxHtmlBytes = 2_000_000;
            if (res.Content.Headers.ContentLength > MaxHtmlBytes) return (null, "ページが大きすぎます。");
            // 大きさの申告が無い応答でも、読んだ量が上限を超えたら打ち切る（全部をメモリに読み込んでから確かめない）
            string html;
            using (var stream = await res.Content.ReadAsStreamAsync(cts.Token))
            using (var ms = new System.IO.MemoryStream())
            {
                var buf = new byte[81920];
                int n;
                while ((n = await stream.ReadAsync(buf.AsMemory(), cts.Token)) > 0)
                {
                    if (ms.Length + n > MaxHtmlBytes) return (null, "ページが大きすぎます。");
                    ms.Write(buf, 0, n);
                }
                System.Text.Encoding enc;
                try { enc = System.Text.Encoding.GetEncoding(res.Content.Headers.ContentType?.CharSet?.Trim('"') ?? "utf-8"); }
                catch (ArgumentException) { enc = System.Text.Encoding.UTF8; }
                html = enc.GetString(ms.ToArray());
            }

            var page = new Uri(PageUrl);
            UpdateInfo? best = null;
            foreach (Match anchor in Regex.Matches(html, "<a\\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                var href = Regex.Match(anchor.Value, "\\bhref\\s*=\\s*(['\\\"])(.*?)\\1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (!href.Success) continue;
                var raw = WebUtility.HtmlDecode(href.Groups[2].Value.Trim());
                if (!Uri.TryCreate(page, raw, out var uri) || !SameOfficialSite(uri)) continue;
                var file = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
                var match = Regex.Match(file, @"^NetCompass_v(\d+[._]\d+(?:[._]\d+){0,2})\.(?:zip|exe)$", RegexOptions.IgnoreCase);
                if (!match.Success || !TryParseVersion(match.Groups[1].Value.Replace('_', '.'), out var ver)) continue;
                if (best == null || ver > best.Version
                    || (ver == best.Version && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !best.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
                    best = new UpdateInfo(ver, "v" + match.Groups[1].Value.Replace('_', '.'), uri.AbsoluteUri, file);
            }
            return best == null ? (null, "公式サイトから最新のダウンロードリンクを読み取れませんでした。") : (best, null);
        }
        catch (OperationCanceledException) { return (null, "サーバーから応答がありませんでした。"); }
        catch (Exception ex) when (ex is HttpRequestException or UriFormatException)
        {
            Program.LogIgnored("UpdateNotifier.FetchLatest", ex);
            return (null, ex.Message);
        }
    }

    internal static bool SameOfficialSite(Uri uri)
    {
        var page = new Uri(PageUrl);
        return uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, page.Host, StringComparison.OrdinalIgnoreCase)
            && uri.Port == page.Port && string.IsNullOrEmpty(uri.UserInfo);
    }

    private static Window? FindOwner()
    {
        var app = Application.Current;
        if (app == null) return null;
        return app.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsActive) ?? app.Windows.OfType<MainWindow>().FirstOrDefault();
    }

    public static void StartBackgroundCheck()
    {
        AsyncHandler.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            if (App.Settings.Data.AutoCheckUpdate) await RunCheckAsync(manual: false);
        }, "UpdateNotifier.StartBackgroundCheck");
    }

    public static async Task RunCheckAsync(bool manual)
    {
        if (Updater.ShowActiveWizard()) return;
        if (_busy)
        {
            if (manual) RetroMessage.Show(FindOwner(), "更新を確認中、または更新の準備中です。", "更新の確認");
            return;
        }
        _busy = true;
        try
        {
            var (info, error) = await FetchLatestAsync();
            var owner = FindOwner();
            if (info == null)
            {
                if (manual) RetroMessage.Show(owner, "更新を確認できませんでした。\n" + error, "更新の確認");
                return;
            }
            if (info.Version <= Current)
            {
                if (manual) RetroMessage.Show(owner, $"お使いの {AboutWindow.AppVersion} は最新です。", "更新の確認");
                return;
            }
            if (!manual && (owner == null || App.Settings.Data.UpdateNoticeVersion == info.VersionText)) return;

            var msg = $"新しいバージョン {info.VersionText} があります（いまは {AboutWindow.AppVersion}）。\n配布ファイル: {info.FileName}";
            var choice = RetroMessage.ShowUpdateChoice(owner, msg, "新しいバージョン");
            App.Settings.Data.UpdateNoticeVersion = info.VersionText;
            App.Settings.Save();
            if (choice == UpdateChoice.Update) await Updater.DownloadAndApplyAsync(info);
            else if (choice == UpdateChoice.OpenSite) OpenPage();
        }
        catch (Exception ex)
        {
            Program.LogIgnored("UpdateNotifier.RunCheckAsync", ex);
            if (manual) RetroMessage.Show(FindOwner(), "更新の確認でエラーが起きました。\n" + ex.Message, "更新の確認");
        }
        finally { _busy = false; }
    }

    internal static void OpenPage()
    {
        try { Process.Start(new ProcessStartInfo(PageUrl) { UseShellExecute = true }); }
        catch (Exception ex) { Program.LogIgnored("UpdateNotifier.OpenPage", ex); }
    }
}

public sealed record UpdateInfo(Version Version, string VersionText, string Url, string FileName)
{
    public string Notes => "";
}
