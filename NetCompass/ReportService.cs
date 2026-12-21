using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetCompass;

/// <summary>
/// 匿名レポート（許可制）。crash.log などの「前回送ったあとに増えた分」だけを、お知らせサーバーに送る。
/// 送る前に、URL・ユーザー名・PC名・メールアドレス・IPアドレスを伏せ字にする。
/// パスワード関係のログ（pwdebug.log）は送らない。端末を区別する ID も付けない。
/// </summary>
public static class ReportService
{
    private static readonly string[] Files = { "crash.log", "ignored.log", "miniview.log" };
    private const int MaxBytesPerFile = 48 * 1024;
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _started;

    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetCompass");
    private static string StatePath => Path.Combine(Dir, "report_state.json");

    public static void Start()
    {
        if (_started) return;
        _started = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            while (true)
            {
                await SendAsync().ConfigureAwait(false);
                await Task.Delay(Interval).ConfigureAwait(false);
            }
        });
    }

    /// <summary>許可されていれば、増えた分を送る。送れなかった分は次回にもう一度送る</summary>
    public static async Task SendAsync()
    {
        if (!App.Settings.Data.ReportsEnabled) return;
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var sent = LoadState();
            var reports = new List<object>();
            var next = new Dictionary<string, long>(sent);
            foreach (var name in Files)
            {
                var path = Path.Combine(Dir, name);
                if (!File.Exists(path)) continue;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long len = fs.Length;
                sent.TryGetValue(name, out var from);
                if (from > len) from = 0;   // ログが切り替わった
                if (from == len) continue;
                bool cut = len - from > MaxBytesPerFile;
                if (cut) from = len - MaxBytesPerFile;
                fs.Position = from;
                var buf = new byte[len - from];
                await fs.ReadExactlyAsync(buf).ConfigureAwait(false);
                var text = Encoding.UTF8.GetString(buf);
                // 途中から読むときは、伏せ字が効かない切れ端が残らないように、最初の行を捨てる
                if (cut) text = text[(text.IndexOf('\n') + 1)..];
                reports.Add(new { name, text = Anonymize(text) });
                next[name] = len;
            }
            if (reports.Count == 0 || !App.Settings.Data.ReportsEnabled) return;

            var json = JsonSerializer.Serialize(new
            {
                app = "NetCompass",
                version = AboutWindow.AppVersion,
                os = Environment.OSVersion.Version.ToString(),
                reports,
            });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var res = await Http.PostAsync(AnnouncementService.ApiBaseUrl + "/api/reports", content).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            File.WriteAllText(StatePath, JsonSerializer.Serialize(next));
        }
        catch (Exception ex) { Program.LogIgnored("ReportService.Send", ex); }
        finally { Gate.Release(); }
    }

    private static Dictionary<string, long> LoadState()
    {
        try
        {
            if (File.Exists(StatePath))
                return JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(StatePath)) ?? new();
        }
        catch (Exception ex) { Program.LogIgnored("ReportService.LoadState", ex); }
        return new();
    }

    internal static string Anonymize(string s)
    {
        const RegexOptions I = RegexOptions.IgnoreCase;
        s = Regex.Replace(s, @"\b(https?|wss?|ftp|file)://[^\s""'<>）」]+", "$1://[URL]", I);
        s = Regex.Replace(s, @"\b(data|blob):[^\s""'<>]+", "$1:[URL]", I);
        s = Regex.Replace(s, @"[\w.+-]+@[\w-]+(\.[\w-]+)+", "[MAIL]");
        s = Regex.Replace(s, @"([A-Z]:[\\/]Users[\\/])[^\\/\r\n""']+", "$1[USER]", I);
        s = Regex.Replace(s, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "[IP]");
        s = Regex.Replace(s, @"\b(?:[a-z0-9-]+\.)+(?:com|net|org|jp|io|dev|app|info)\b(?!\.[A-Z])", "[HOST]");
        foreach (var (word, mark) in new[] { (Environment.UserName, "[USER]"), (Environment.MachineName, "[PC]") })
            if (word.Length >= 3) s = s.Replace(word, mark, StringComparison.OrdinalIgnoreCase);
        return s;
    }
}
