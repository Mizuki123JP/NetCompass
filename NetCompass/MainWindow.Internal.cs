using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>netcompass://about・help・net の内部ページ</summary>
public partial class MainWindow : Window
{
    // ページ内のボタンからの操作であることを確かめる合言葉（外部のサイトは知ることができない）
    private static readonly string InternalKey = Guid.NewGuid().ToString("N");

    /// <summary>内部ページ名（about / help / net）。それ以外は null</summary>
    public static string? InternalName(string? url)
    {
        if (url == null || !url.Trim().StartsWith("netcompass:", StringComparison.OrdinalIgnoreCase)) return null;
        var s = url.Trim().Substring("netcompass:".Length).TrimStart('/');
        int i = s.IndexOfAny(new[] { '/', '?', '#' });
        var name = (i < 0 ? s : s.Substring(0, i)).ToLowerInvariant();
        return name is "about" or "help" or "net" ? name : null;
    }

    private void ShowInternal(BrowserTab tab, CoreWebView2 core, string url)
    {
        if (InternalName(url) is not { } name) return;
        string Query(string key)
        {
            int q = url.IndexOf('?');
            if (q < 0) return "";
            foreach (var pair in url.Substring(q + 1).Split('&'))
                if (pair.StartsWith(key + "=")) return Uri.UnescapeDataString(pair.Substring(key.Length + 1));
            return "";
        }

        // 操作（接続テストなど）は、そのページを表示しているタブからだけ受け付ける
        // 接続テストは、エラー画面のボタンからも受け付ける
        bool trusted = Query("k") == InternalKey
            && ((tab.ShowingPortal && tab.InternalPage == name) || (name == "net" && tab.ErrorUrl != null));
        if (trusted && Query("a") == "update") { AsyncHandler.Run(() => UpdateNotifier.RunCheckAsync(true), "Internal.Update"); return; }
        if (trusted && Query("a") is "safe" or "normal")
        {
            if (!App.ConfirmAbortDownloads()) return;
            SessionBackup.SnapshotNow();   // 再起動で閉じるタブを、バックアップに残す
            if (!App.RestartApp(Query("a") == "safe")) StatusText.Text = "再起動できませんでした";
            return;
        }
        if (trusted && Query("a") == "data")
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetCompass");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
            }
            catch (Exception ex) { Program.LogIgnored("Internal.OpenData", ex); }
            return;
        }
        string target = trusted && name == "net" ? Query("q").Trim() : "";

        // 移動の取り消しと外部アプリ起動の通知が続けて来ても、1回だけ扱う
        if (tab.LastInternalUrl == url && (DateTime.UtcNow - tab.LastPortalShown).TotalMilliseconds < 400) return;
        tab.LastInternalUrl = url;
        tab.LastPortalShown = DateTime.UtcNow;
        tab.ShowingPortal = true;     // 履歴に残さないなど、新しいタブのページと同じ扱い
        tab.ShowingStealthStart = false;
        tab.InternalPage = name;
        tab.ErrorUrl = null;

        if (name == "about") core.NavigateToString(AboutHtml(core));
        else if (name == "help") core.NavigateToString(HelpHtml());
        else if (target.Length == 0) core.NavigateToString(NetHtml("", ""));
        else AsyncHandler.Run(() => RunNetTestAsync(tab, core, target), "Internal.NetTest");
        if (tab == _current) AddressBox.Text = DisplayUrl(tab);
    }

    private static string H(string s) => WebUtility.HtmlEncode(s);

    private static string InternalHtml(string title, string body) => ThemeManager.MetroPageCss(InternalHtmlRaw(title, body));

    private static string InternalHtmlRaw(string title, string body) => $@"<!DOCTYPE html>
<html lang=""ja""><head><meta charset=""utf-8""><title>{H(title)}</title><style>
  html{{min-height:100%;background:linear-gradient(#F6F8FC,#E4EAF4) fixed;}}
  body{{margin:0;font-family:Meiryo,'Yu Gothic UI',sans-serif;color:#1F2D45;font-size:13px;line-height:1.8;}}
  .wrap{{max-width:680px;margin:0 auto;padding:48px 32px;}}
  h1{{font-size:24px;color:#2B5496;margin:0 0 16px;}} h2{{font-size:15px;color:#2B5496;margin:20px 0 6px;}}
  table{{width:100%;border-collapse:collapse;background:#fff;border:1px solid #7F8FA9;}}
  td{{padding:5px 12px;border-bottom:1px solid #DCE4F0;vertical-align:top;word-break:break-all;}} td:first-child{{width:32%;font-weight:bold;word-break:normal;}}
  button,a.btn{{display:inline-block;margin:14px 8px 0 0;padding:5px 18px;border:1px solid #7F8FA9;background:linear-gradient(#FFF,#DCE4F0);color:#1F2D45;font:inherit;text-decoration:none;cursor:pointer;}}
  input{{width:65%;padding:6px 8px;border:1px solid #7F8FA9;font:inherit;}}
  .ok{{color:#1E7A34;}} .ng{{color:#B03030;}}
  /* Noa は見出しの下の線にとまる */
  .hd{{display:flex;align-items:flex-end;justify-content:space-between;gap:12px;margin:0 0 16px;border-bottom:1px solid #7F8FA9;}}
  .hd h1{{margin:0 0 4px;}}
  {Mascot.Css}
</style></head><body><div class=""wrap""><div class=""hd""><h1>{H(title)}</h1>{Mascot.Html}</div>
{body}
</div></body></html>";

    private static string Rows(IEnumerable<(string, string)> rows)
        => "<table>" + string.Concat(rows.Select(r => $"<tr><td>{H(r.Item1)}</td><td>{H(r.Item2)}</td></tr>")) + "</table>";

    private static string AboutHtml(CoreWebView2 core) => InternalHtml("NetCompass について",
        Rows(new[]
        {
            ("NetCompass", AboutWindow.AppVersion),
            ("WebView2", core.Environment.BrowserVersionString),
            (".NET", Environment.Version.ToString()),
            ("Windows", Environment.OSVersion.Version.ToString()),
            ("データの保存場所", @"%LocalAppData%\NetCompass"),
            ("起動の状態", App.SafeMode ? "セーフモード" : "通常"),
        })
        + $@"<a class=""btn"" href=""netcompass://about?k={InternalKey}&amp;a=update"">更新を確認</a>"
        + $@"<a class=""btn"" href=""netcompass://about?k={InternalKey}&amp;a=data"">データフォルダーを開く</a>"
        + $@"<a class=""btn"" href=""netcompass://about?k={InternalKey}&amp;a={(App.SafeMode ? "normal" : "safe")}"">{(App.SafeMode ? "通常モードで再起動" : "セーフモードで再起動")}</a>"
        + @"<a class=""btn"" href=""netcompass://help"">ヘルプ</a><a class=""btn"" href=""netcompass://net"">接続テスト</a>");

    private static string HelpHtml() => InternalHtml("ヘルプ",
        "<h2>タブとウィンドウ</h2>" + Rows(new[] { ("Ctrl+T", "新しいタブ"), ("Ctrl+W", "タブを閉じる"), ("Ctrl+Shift+T", "閉じたタブを開き直す"), ("Ctrl+Shift+A", "タブの検索"), ("Ctrl+M", "タブをミュート"), ("Ctrl+N", "新しいウィンドウ"), ("Ctrl+Shift+N", "新しい Stealth ウィンドウ") })
        + "<h2>ページ</h2>" + Rows(new[] { ("Alt+← / Alt+→", "戻る・進む"), ("F5", "最新の情報に更新"), ("Ctrl+F", "ページ内を検索"), ("Ctrl++ / Ctrl+- / Ctrl+0", "拡大・縮小・100%"), ("F9", "リーダーモード"), ("F11", "全画面表示"), ("Ctrl+S", "名前を付けて保存"), ("Ctrl+P", "印刷") })
        + "<h2>保存と整理</h2>" + Rows(new[] { ("Ctrl+D", "お気に入りに追加"), ("Ctrl+H", "履歴"), ("Ctrl+J", "ダウンロード"), ("Ctrl+Shift+D", "あとで読む"), ("Alt+M", "メモを追加"), ("Alt+H", "選択した文字をハイライト"), ("Alt+K", "アンカーを追加"), ("Ctrl+Shift+B", "スクラップブック") })
        + "<h2>道具</h2>" + Rows(new[] { ("Ctrl+Shift+P", "クイックコマンド"), ("Ctrl+,", "環境設定"), ("F12", "開発者ツール"), ("Shift+Esc", "タスクマネージャー"), ("Ctrl+Shift+Delete", "閲覧データの削除") })
        + "<h2>NetCompass のページ</h2>" + Rows(new[] { ("netcompass://newtab", "新しいタブのポータル"), ("netcompass://about", "バージョン情報"), ("netcompass://help", "このページ"), ("netcompass://net", "接続テスト") }));

    private static string NetHtml(string target, string result) => InternalHtml("接続テスト",
        $@"<p>アドレスを入れると、名前解決・ポートへの接続・証明書を順に確認します。プロキシは使わず、直接つなぎます。</p>
<input id=""q"" placeholder=""例: example.com または localhost:8080"" value=""{H(target)}""><button id=""go"">確認する</button>
{result}
<script>
  var q = document.getElementById('q');
  function go() {{ if (q.value.trim()) location.href = 'netcompass://net?k={InternalKey}&q=' + encodeURIComponent(q.value.trim()); }}
  document.getElementById('go').onclick = go;
  q.onkeydown = function (e) {{ if (e.key === 'Enter' && !e.isComposing) go(); }};
  q.focus();
</script>");

    private async Task RunNetTestAsync(BrowserTab tab, CoreWebView2 core, string target)
    {
        var url = tab.LastInternalUrl;
        core.NavigateToString(NetHtml(target, "<p>確認中…</p>"));
        var rows = new List<string>();
        void Add(string name, bool ok, string text)
            => rows.Add($@"<tr><td>{H(name)}</td><td class=""{(ok ? "ok" : "ng")}"">{(ok ? "○" : "×")} {H(text)}</td></tr>");

        if (!Uri.TryCreate(target.Contains("://") ? target : "https://" + target, UriKind.Absolute, out var u) || u.Host.Length == 0 || u.Port <= 0)
            Add("アドレス", false, "アドレスの形が正しくありません。");
        else
        {
            string step = "名前解決";
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var ips = await Dns.GetHostAddressesAsync(u.DnsSafeHost, cts.Token);
                Add(step, ips.Length > 0, string.Join(", ", ips.Select(x => x.ToString())));
                step = $"ポート {u.Port}";
                using var tcp = new TcpClient(AddressFamily.InterNetworkV6);
                tcp.Client.DualMode = true;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                await tcp.ConnectAsync(ips, u.Port, cts.Token);
                Add(step, true, $"接続できました（{watch.ElapsedMilliseconds} ミリ秒）");
                if (u.Scheme == Uri.UriSchemeHttps)
                {
                    step = "証明書";
                    var errors = SslPolicyErrors.None;
                    string expires = "";
                    // 内容を調べるだけなので、エラーがあっても握手は最後まで進める（データは送らない）
                    using var ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, e) =>
                    {
                        errors = e;
                        if (cert is System.Security.Cryptography.X509Certificates.X509Certificate2 c2) expires = c2.NotAfter.ToString("yyyy/MM/dd");
                        return true;
                    });
                    await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = u.DnsSafeHost }, cts.Token);
                    Add(step, errors == SslPolicyErrors.None, (errors == SslPolicyErrors.None ? "問題ありません" : "問題があります: " + errors) + $"（有効期限 {expires}）");
                }
            }
            catch (OperationCanceledException) { Add(step, false, "時間内に返事がありませんでした。"); }
            catch (SocketException ex) { Add(step, false, ex.SocketErrorCode == SocketError.ConnectionRefused ? "接続を拒否されました。" : ex.Message); }
            catch (Exception ex) { Add(step, false, ex.Message); }
        }

        // 待っている間に別のページへ移った・タブを閉じたときは、何もしない
        if (!_tabs.Contains(tab) || !tab.ShowingPortal || tab.LastInternalUrl != url || tab.WebView.CoreWebView2 != core) return;
        core.NavigateToString(NetHtml(target, "<h2>結果</h2><table>" + string.Concat(rows) + "</table>"));
    }
}
