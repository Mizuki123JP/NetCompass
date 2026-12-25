using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>ファイル → プロパティ の画面。ここで集めた情報は表示するだけで、保存も送信もしない</summary>
public static class PageInfoWindow
{
    // ページの中の情報を読むだけのスクリプト（ページは書き換えない）
    private const string Script = """
    (() => {
      const d = document, n = performance.getEntriesByType('navigation')[0], res = performance.getEntriesByType('resource');
      const meta = k => (d.querySelector(`meta[name="${k}" i],meta[property="${k}" i]`)?.content || '').slice(0, 500);
      const count = s => d.querySelectorAll(s).length;
      let storage = null; try { storage = [localStorage.length, sessionStorage.length]; } catch {}
      return {
        type: d.contentType, charset: d.characterSet, lang: d.documentElement?.lang || '',
        mode: d.compatMode === 'CSS1Compat' ? '標準モード' : '互換モード（Quirks）',
        modified: d.lastModified, referrer: d.referrer,
        desc: meta('description') || meta('og:description'), keywords: meta('keywords'), author: meta('author'), generator: meta('generator'),
        canonical: d.querySelector('link[rel="canonical" i]')?.href || '',
        view: [innerWidth, innerHeight], size: [d.documentElement?.scrollWidth || 0, d.documentElement?.scrollHeight || 0],
        chars: (d.body?.innerText || '').replace(/\s/g, '').length,
        elements: count('*'), links: count('a[href]'), images: d.images.length, scripts: d.scripts.length,
        styles: d.styleSheets.length, frames: count('iframe,frame'), forms: d.forms.length, media: count('video,audio'),
        status: n?.responseStatus || 0, protocol: n?.nextHopProtocol || '',
        ttfb: n?.responseStart || 0, dom: n?.domContentLoadedEventEnd || 0, load: n?.loadEventEnd || 0,
        requests: res.length + (n ? 1 : 0), bytes: res.reduce((a, r) => a + r.transferSize, n?.transferSize || 0),
        storage
      };
    })()
    """;

    public static void Show(Window owner, BrowserTab tab, CoreWebView2 core)
    {
        var app = Application.Current;
        bool internalPage = tab.ShowingStealthStart || tab.ShowingPortal;
        var url = tab.ShowingStealthStart ? "" : tab.ShowingPortal ? PortalPage.Marker : tab.ErrorUrl ?? core.PageUrl() ?? "";

        var win = new Window
        {
            Style = (Style)app.FindResource("NcWindow"),
            Title = "プロパティ",
            Width = 600, Height = 620, MinWidth = 420, MinHeight = 300,
            ShowInTaskbar = false, Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontSize = 12,
        };
        WindowSizeMemory.Attach(win, "PageInfoWindow");
        win.SetResourceReference(Window.BackgroundProperty, "C_EEF2F8");
        win.SetResourceReference(Window.FontFamilyProperty, "MainFont");

        var body = new StackPanel { Margin = new Thickness(18, 8, 18, 14) };
        var report = new StringBuilder();

        void Section(string name)
        {
            var head = new TextBlock { Text = name, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 3) };
            var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = head, Margin = new Thickness(0, 0, 0, 3) };
            line.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            body.Children.Add(line);
            report.AppendLine().AppendLine($"■ {name}");
        }

        void Row(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var l = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
            l.SetResourceReference(TextBlock.ForegroundProperty, "C_4B5A75");
            // 値は、選んでコピーできるようにする
            var v = new TextBox
            {
                Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent, Padding = new Thickness(0),
                MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            v.SetResourceReference(Control.ForegroundProperty, "NcTextBrush");
            Grid.SetColumn(v, 1);
            grid.Children.Add(l);
            grid.Children.Add(v);
            body.Children.Add(grid);
            report.AppendLine($"{label}: {value}");
        }

        Uri.TryCreate(url, UriKind.Absolute, out var uri);
        bool web = uri != null && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        Section("全般");
        Row("タイトル", tab.Title);
        Row("アドレス (URL)", UrlHelper.ToDisplay(url));
        Row("プロトコル", ErrorPage.IsCertBypassed(url, tab.IsStealth || (owner as MainWindow)?.IsStealth == true) ? "https（証明書エラーを無視して開いています。安全ではありません）"
                        : url.StartsWith("https://") ? "https（暗号化された接続）"
                        : url.StartsWith("http://") ? "http（暗号化されていない接続）"
                        : url.StartsWith("file:") ? "ローカルファイル" : "その他");
        if (web)
        {
            Row("ホスト名", uri!.Host);
            Row("ポート", uri.Port.ToString());
            Row("パス", UrlHelper.ToDisplay(uri.AbsolutePath));
            Row("クエリ", UrlHelper.ToDisplay(uri.Query));
            Row("フラグメント", UrlHelper.ToDisplay(uri.Fragment));
        }
        if (uri is { IsFile: true } && System.IO.File.Exists(uri.LocalPath))
        {
            var f = new System.IO.FileInfo(uri.LocalPath);
            Row("ファイルの場所", f.FullName);
            Row("ファイルサイズ", Bytes(f.Length));
            Row("更新日時", f.LastWriteTime.ToString("yyyy/MM/dd HH:mm:ss"));
        }
        if (tab.ErrorUrl != null) Row("状態", "読み込みに失敗したため、詳しい情報はありません");

        var copy = new Button { Content = "すべてコピー(_C)", Style = (Style)app.FindResource("DialogButton"), IsEnabled = false };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(report.ToString().Trim()); copy.Content = "コピーしました"; }
            catch (Exception ex) { Program.LogIgnored("PageInfoWindow.Copy", ex); copy.Content = "コピーできませんでした"; }
        };
        var close = new Button { Content = "閉じる", Style = (Style)app.FindResource("DialogButton"), IsCancel = true, IsDefault = true };
        close.Click += (_, _) => win.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 6, 8, 6) };
        buttons.Children.Add(copy);
        buttons.Children.Add(close);

        var bar = new Border { Style = (Style)app.FindResource("Band"), Child = buttons };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        win.Content = root;

        // 画面を先に出してから、時間のかかる情報を順に足す。1つが失敗しても、ほかは表示する
        win.Loaded += (_, _) => AsyncHandler.Run(async () =>
        {
            if (!internalPage && tab.ErrorUrl == null)
            {
                if (url.StartsWith("https://"))
                    await Try("Security", async () => await AddSecurity(core, Section, Row));
                await Try("Page", async () => AddPage(await core.ExecuteScriptAsync(Script).WaitAsync(TimeSpan.FromSeconds(3)), Section, Row));
                if (web)
                    await Try("Cookie", async () =>
                    {
                        var cookies = await core.CookieManager.GetCookiesAsync(url).WaitAsync(TimeSpan.FromSeconds(3));
                        Section("プライバシー");
                        Row("Cookie", $"{cookies.Count} 個（うち終了時に消えるもの {cookies.Count(c => c.IsSession)} 個）");
                        Row("ブロックした通信", $"{tab.BlockedCount} 件");
                    });
                await Try("Zoom", () =>
                {
                    Section("表示");
                    Row("拡大率", $"{Math.Round(tab.WebView.ZoomFactor * 100)}%");
                    return Task.CompletedTask;
                });
            }
            copy.IsEnabled = true;
        }, "PageInfoWindow.Loaded");

        SubWindow.Open(win);
    }

    private static async Task Try(string what, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Program.LogIgnored("PageInfoWindow." + what, ex); }
    }

    /// <summary>接続の暗号化と、サーバー証明書の情報（開発者ツールの機能で読む）</summary>
    private static async Task AddSecurity(CoreWebView2 core, Action<string> section, Action<string, string?> row)
    {
        var received = new TaskCompletionSource<string>();
        var receiver = core.GetDevToolsProtocolEventReceiver("Security.visibleSecurityStateChanged");
        void OnState(object? s, CoreWebView2DevToolsProtocolEventReceivedEventArgs e) => received.TrySetResult(e.ParameterObjectAsJson);
        receiver.DevToolsProtocolEventReceived += OnState;
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Security.enable", "{}");
            using var doc = JsonDocument.Parse(await received.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            var state = doc.RootElement.GetProperty("visibleSecurityState");
            section("セキュリティ");
            row("接続の状態", Str(state, "securityState") switch
            {
                "secure" => "安全",
                "neutral" => "一部に注意が必要",
                "insecure" or "insecure-broken" => "安全ではありません",
                var other => other,
            });
            if (!state.TryGetProperty("certificateSecurityState", out var c)) return;
            row("暗号化の方式", string.Join(" / ", new[] { Str(c, "protocol"), Str(c, "cipher"), Str(c, "keyExchangeGroup") }.Where(x => x.Length > 0)));
            row("証明書の発行先", Str(c, "subjectName"));
            row("証明書の発行者", Str(c, "issuer"));
            row("有効期間の開始", Date(c, "validFrom"));
            if (c.TryGetProperty("validTo", out var to))
            {
                var end = DateTimeOffset.FromUnixTimeSeconds((long)to.GetDouble());
                var days = (int)Math.Floor((end - DateTimeOffset.Now).TotalDays);
                row("有効期限", $"{end.LocalDateTime:yyyy/MM/dd HH:mm}（{(days >= 0 ? $"あと {days} 日" : "期限切れ")}）");
            }
        }
        finally
        {
            receiver.DevToolsProtocolEventReceived -= OnState;
            await Try("SecurityDisable", async () => await core.CallDevToolsProtocolMethodAsync("Security.disable", "{}"));
        }
    }

    private static void AddPage(string json, Action<string> section, Action<string, string?> row)
    {
        using var doc = JsonDocument.Parse(json);
        var p = doc.RootElement;
        if (p.ValueKind != JsonValueKind.Object) return;
        double Num(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        string Count(string k) => Num(k).ToString("N0", CultureInfo.CurrentCulture);
        string? Ms(string k) => Num(k) > 0 ? $"{Num(k) / 1000:0.00} 秒" : null;
        string? Pair(string k, string unit) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array
            ? $"{v[0].GetDouble():N0} × {v[1].GetDouble():N0} {unit}" : null;

        section("ドキュメント");
        row("種類 (MIME)", Str(p, "type"));
        row("文字コード", Str(p, "charset"));
        row("言語", Str(p, "lang"));
        row("描画モード", Str(p, "mode"));
        row("最終更新日時", Str(p, "modified"));   // サーバーが知らせないときは、読み込んだ時刻になる
        row("参照元", UrlHelper.ToDisplay(Str(p, "referrer")));
        row("説明", Str(p, "desc"));
        row("キーワード", Str(p, "keywords"));
        row("作成者", Str(p, "author"));
        row("作成ツール", Str(p, "generator"));
        row("正規のURL", UrlHelper.ToDisplay(Str(p, "canonical")));

        section("ページの内容");
        row("文字数（空白除く）", Count("chars"));
        row("要素の数", Count("elements"));
        row("リンク / 画像", $"{Count("links")} / {Count("images")}");
        row("スクリプト / スタイル", $"{Count("scripts")} / {Count("styles")}");
        row("フレーム / フォーム", $"{Count("frames")} / {Count("forms")}");
        row("動画・音声", Count("media"));
        row("ページの大きさ", Pair("size", "px"));
        row("表示領域", Pair("view", "px"));
        if (p.TryGetProperty("storage", out var s) && s.ValueKind == JsonValueKind.Array)
            row("サイト内の保存データ", $"localStorage {s[0].GetInt32()} 件 / sessionStorage {s[1].GetInt32()} 件");

        section("読み込み");
        if (Num("status") > 0) row("HTTP ステータス", Num("status").ToString("0"));
        row("通信方式", Str(p, "protocol"));
        row("応答開始まで", Ms("ttfb"));
        row("本文の解析完了まで", Ms("dom"));
        row("読み込み完了まで", Ms("load"));
        row("読み込んだファイル数", Count("requests"));
        row("転送量（分かる分）", Bytes((long)Num("bytes")));   // 別サイトのファイルやキャッシュは 0 になることがある
    }

    private static string Str(JsonElement e, string key)
        => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string? Date(JsonElement e, string key)
        => e.TryGetProperty(key, out var v) ? $"{DateTimeOffset.FromUnixTimeSeconds((long)v.GetDouble()).LocalDateTime:yyyy/MM/dd HH:mm}" : null;

    private static string Bytes(long n)
        => n >= 1024 * 1024 ? $"{n / 1048576.0:0.00} MB" : n >= 1024 ? $"{n / 1024.0:0.0} KB" : $"{n} バイト";
}
