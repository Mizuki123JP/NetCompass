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
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(next));
            File.Move(tmp, StatePath, overwrite: true);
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
        // Users 以外のフォルダーやネットワーク上のパス。不具合を追えるように、.cs のファイル名だけは残す
        s = Regex.Replace(s, @"(['""])(?:[A-Z]:[\\/]|\\\\)(?![^'""\r\n]*\.cs['""])[^\r\n]*?\1", "$1[PATH]$1", I);   // 引用符で囲まれたパス
        s = Regex.Replace(s, @"(?<![A-Z])(?:[A-Z]:[\\/](?!Users[\\/]\[USER\])|\\\\)[^\r\n""<>|:]*", m =>
        {
            var file = m.Value[(m.Value.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
            return file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? @"[PATH]\" + file : "[PATH]";
        }, I);
        // Users の下は、ユーザー名だけでなく、その先のフォルダー名・ファイル名も伏せる
        s = Regex.Replace(s, @"([A-Z]:[\\/]Users[\\/]\[USER\])[\\/][^\r\n""'<>|:]*", "$1\\[PATH]", I);
        s = Regex.Replace(s, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "[IP]");
        // IPv6（時刻などを巻き込まないよう、アドレスとして読めるものだけ）
        s = Regex.Replace(s, @"(?<![\w:])[0-9a-f]{0,4}(?::[0-9a-f]{0,4}){2,7}(?:%\w+)?(?![\w:])", m =>
            m.Value.Length > 2 && System.Net.IPAddress.TryParse(m.Value, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[IP]" : m.Value, I);
        s = Regex.Replace(s, @"\b(?:[a-z0-9-]+\.)+(?:com|net|org|jp|io|dev|app|info)\b(?!\.[A-Z])", "[HOST]");
        // そのほかの国別などのドメイン。クラス名（System.Windows.Shop など）を巻き込まないよう、小文字だけのものに限る
        s = Regex.Replace(s, @"\b(?:[a-z0-9-]+\.)+(?:uk|de|fr|it|es|nl|ru|cn|kr|tw|hk|in|au|ca|br|us|eu|ch|se|tv|cc|me|co|ai|xyz|top|site|online|shop|store|blog|biz|tokyo|edu|gov|local|lan)\b(?!\.[A-Za-z])", "[HOST]");
        // 上の一覧にないドメイン（.moe など）。ファイル名と、大文字を含む .NET の型名は残す
        s = Regex.Replace(s, @"(?<![\w.\-\\/])(?:[\p{Ll}\p{Lo}\p{Lm}0-9\-]+\.)+(?:xn--[a-z0-9\-]+|(?!(?:cs|dll|exe|pdb|json|log|txt|js|mjs|css|htm|html|xaml|xml|config|png|jpg|jpeg|gif|webp|svg|ico|wav|tmp|dat|bak|key|csv|pdf|ncdownload)(?![\p{L}0-9]))[\p{Ll}\p{Lo}\p{Lm}]{2,})(?![\p{L}0-9_\-]|\.[\p{L}0-9])", "[HOST]");
        foreach (var (word, mark) in new[] { (Environment.UserName, "[USER]"), (Environment.MachineName, "[PC]") })
            if (word.Length >= 3) s = s.Replace(word, mark, StringComparison.OrdinalIgnoreCase);
        return s;
    }
}
