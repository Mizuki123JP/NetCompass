using System.IO;
using Microsoft.Web.WebView2.Core;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;

namespace NetCompass;

/// <summary>
/// 広告ブロック。組み込みドメインと EasyList の URL/ドメインルールを確認する。
/// EasyList の全ドメインを WebView2 に個別登録すると、タブを開くたびに大量の COM 呼び出しが発生して
/// UI が固まるため、WebView2 にはワイルドカードを1つだけ登録し、受信した URL を高速なホスト検索で判定する。
/// EasyList の読み込み・更新・解析はすべてバックグラウンドで行う。
/// </summary>
public static class AdBlock
{
    private static readonly string[] Domains =
    {
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "googletagservices.com",
        "2mdn.net", "adservice.google.com", "adservice.google.co.jp",
        "amazon-adsystem.com", "adnxs.com", "rubiconproject.com", "pubmatic.com", "openx.net",
        "casalemedia.com", "indexww.com", "smartadserver.com", "adform.net", "adsrvr.org",
        "bidswitch.net", "contextweb.com", "lijit.com", "teads.tv", "yieldmo.com",
        "spotxchange.com", "springserve.com", "tremorhub.com", "advertising.com", "adtechus.com",
        "media.net", "criteo.com", "criteo.net", "mathtag.com", "serving-sys.com",
        "flashtalking.com", "adroll.com", "undertone.com", "triplelift.com", "3lift.com",
        "gumgum.com", "sharethrough.com", "zedo.com", "adsafeprotected.com", "moatads.com",
        "taboola.com", "outbrain.com", "revcontent.com", "mgid.com", "zemanta.com",
        "popads.net", "propellerads.com",
        "yads.yjtag.yahoo.co.jp", "yads.c.yimg.jp", "i-mobile.co.jp", "nend.net", "microad.jp",
        "ad-stir.com", "adingo.jp", "impact-ad.jp", "fluct.jp", "adlantis.jp",
        "genieesspv.jp", "amoad.com", "adm.shinobi.jp",
    };

    private static readonly HashSet<string> BuiltInDomains = new(Domains, StringComparer.OrdinalIgnoreCase);
    private static readonly object FilterGate = new();
    private static readonly object LoadGate = new();
    private static readonly HttpClient FilterHttp = new() { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly string FilterPath = Path.Combine(JsonFile.Dir, "easylist.txt");
    private static readonly string FilterStampPath = Path.Combine(JsonFile.Dir, "easylist.updated");
    private const string FilterUrl = "https://easylist-downloads.adblockplus.org/easylist.txt";

    // スナップショットを丸ごと差し替える。リクエスト処理中にロックしたり辞書を変更したりしない。
    private sealed class FilterData
    {
        public HashSet<string> BlockedHosts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> AllowedHosts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>$important 付きのルールで止めるホスト（例外ルールより優先する）</summary>
        public HashSet<string> ImportantHosts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Regex[]> BlockedUrlPatterns { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Regex[]> AllowedUrlPatterns { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static FilterData _filterData = new();
    private static bool _loadStarted;
    private static bool _updateStarted;
    private static readonly ConditionalWeakTable<CoreWebView2, object> AttachedCores = new();

    private static void EnsureFilterLoad()
    {
        lock (FilterGate)
        {
            if (_loadStarted) return;
            _loadStarted = true;
        }

        // ファイル読み込み・大量ルールの解析を UI スレッドで実行しない。
        _ = Task.Run(LoadFilterFile);
    }

    /// <summary>EasyList のドメイン/URLルールをバックグラウンドで解析して公開する。</summary>
    private static bool LoadFilterFile()
    {
        // 起動直後の読み込みと、ダウンロード後の読み込みが重ならないよう、順番に行う
        // （あとから終わった古い内容が、新しい内容を上書きしないように）
        lock (LoadGate)
        try
        {
            if (!File.Exists(FilterPath)) return false;

            var importantHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var blockedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var blocked = new Dictionary<string, List<Regex>>(StringComparer.OrdinalIgnoreCase);
            var allowed = new Dictionary<string, List<Regex>>(StringComparer.OrdinalIgnoreCase);
            int parsedRules = 0;
            const int maxUrlRules = 16000;

            foreach (var raw in File.ReadLines(FilterPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('!') || line.StartsWith('[')) continue;

                bool exception = line.StartsWith("@@", StringComparison.Ordinal);
                if (exception) line = line[2..];
                int option = line.IndexOf('$');
                bool important = false;
                if (option >= 0)
                {
                    // オプション付きのルールは、条件（$domain= や種類の指定など）を扱えないため、
                    // 条件を捨てて全体に適用してしまわないよう、扱えるオプションだけのときに限って使う。
                    // 例外ルール（@@）で条件が消えると、そのホスト全体を無条件に許可してしまう。
                    var opts = line[(option + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (!opts.All(o => o is "third-party" or "3p" or "important")) continue;
                    important = opts.Contains("important");
                    line = line[..option];
                }

                // 現在の実装で扱うのはホストを特定できる ||domain... 形式。
                // 汎用の全URL正規表現を全リクエストに総当たりすると、広告ブロック自体が重くなるため対象外とする。
                if (!line.StartsWith("||", StringComparison.Ordinal)) continue;

                string rest = line[2..];
                // 末尾の | は「URL がここで終わる」の意味。文字として扱うと一致しないので、あとで $ に変える
                bool endAnchor = rest.Length > 1 && rest.EndsWith('|') && !rest.EndsWith("||", StringComparison.Ordinal);
                if (endAnchor) rest = rest[..^1];
                int stop = rest.IndexOfAny(new[] { '/', '^', '*', '|', '?' });
                string host = stop >= 0 ? rest[..stop] : rest;
                if (host.Length == 0 || !IsFilterHost(host)) continue;

                string suffix = stop >= 0 ? rest[stop..] : "";
                if (endAnchor && suffix.Length == 0) continue;   // ホスト名だけで終わる指定は扱わない
                bool wholeHost = suffix.Length == 0 || suffix == "^";
                if (wholeHost)
                {
                    (exception ? allowedHosts : blockedHosts).Add(host);
                    if (important && !exception) importantHosts.Add(host);
                    continue;
                }

                if (parsedRules >= maxUrlRules) continue;
                string expression = "^[a-z]+://(?:[^/]+\\.)?" + Regex.Escape(rest)
                    .Replace(@"\*", ".*")
                    .Replace(@"\^", "(?:[^a-zA-Z0-9_.%-]|$)")
                    + (endAnchor ? "$" : "");
                try
                {
                    // Compiled は大量ルールの初回 JIT コストが大きいため使用しない。
                    var regex = new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(20));
                    var target = exception ? allowed : blocked;
                    if (!target.TryGetValue(host, out var list)) target[host] = list = new List<Regex>();
                    list.Add(regex);
                    parsedRules++;
                }
                catch (ArgumentException) { }
            }

            var snapshot = new FilterData
            {
                BlockedHosts = blockedHosts,
                AllowedHosts = allowedHosts,
                ImportantHosts = importantHosts,
                BlockedUrlPatterns = blocked.ToDictionary(x => x.Key, x => x.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
                AllowedUrlPatterns = allowed.ToDictionary(x => x.Key, x => x.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
            };
            Volatile.Write(ref _filterData, snapshot);
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("AdBlock.LoadFilterFile", ex); return false; }
    }

    /// <summary>初回および24時間ごとに EasyList を取得。失敗時は既存リストを保ち、1時間後に再試行する。</summary>
    private static void EnsureFilterUpdate()
    {
        lock (FilterGate)
        {
            if (_updateStarted) return;
            _updateStarted = true;
        }

        _ = Task.Run(async () =>
        {
            while (true)
            {
                bool succeeded = false;
                try
                {
                    bool due = !File.Exists(FilterStampPath)
                        || DateTime.UtcNow - File.GetLastWriteTimeUtc(FilterStampPath) > TimeSpan.FromHours(24);
                    if (due)
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        var text = await FilterHttp.GetStringAsync(FilterUrl, cts.Token).ConfigureAwait(false);
                        if (text.Length < 1000 || text.Length > 15_000_000)
                            throw new InvalidDataException("EasyList のサイズが不正です。");

                        Directory.CreateDirectory(JsonFile.Dir);
                        var temp = FilterPath + ".tmp";
                        await File.WriteAllTextAsync(temp, text, cts.Token).ConfigureAwait(false);
                        lock (LoadGate)   // 読み込み中のファイルを置き換えないように
                        {
                            File.Move(temp, FilterPath, true);
                        }
                        // 読み込みに成功したときだけ「更新済み」の印を付ける（失敗したら1時間後にやり直す）
                        if (!await Task.Run(LoadFilterFile).ConfigureAwait(false))
                            throw new InvalidDataException("EasyList を読み込めませんでした。");
                        lock (LoadGate) File.WriteAllText(FilterStampPath, DateTime.UtcNow.ToString("O"));
                    }
                    succeeded = true;
                }
                catch (Exception ex) { Program.LogIgnored("AdBlock.UpdateEasyList", ex); }

                await Task.Delay(succeeded ? TimeSpan.FromHours(24) : TimeSpan.FromHours(1)).ConfigureAwait(false);
            }
        });
    }

    private static void RegisterCore(CoreWebView2 core)
    {
        lock (FilterGate)
        {
            if (AttachedCores.TryGetValue(core, out _)) return;
            AttachedCores.Add(core, new object());
        }

        try
        {
            // EasyList の数千ドメインを個別登録しない。1件だけ登録し、ホスト検索で即座に振り分ける。
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        }
        catch (Exception ex) { Program.LogIgnored("AdBlock.RegisterCore", ex); }
    }

    /// <summary>1つの WebView2 に広告ブロックをつなぐ（同じ Core への二重登録を避ける）。</summary>
    public static void Attach(CoreWebView2 core, Func<string?> currentPage, Action onBlocked)
    {
        EnsureFilterLoad();
        EnsureFilterUpdate();
        RegisterCore(core);

        // Attach を複数回呼んでもイベントを重ねない。
        // WebView2 の Core はタブが移動しても同じものを使い続ける。
        lock (FilterGate)
        {
            if (!AttachedHandlers.TryGetValue(core, out _))
            {
                var nav = new NavState();
                AttachedHandlers.Add(core, nav);
                // トップレベルの移動先を控える。ユーザーが（検索結果などから）広告会社のサイト自体を開こうとしたときに、
                // ページ本体まで止めてしまわないため（リダイレクトでも NavigationStarting が来る）
                core.NavigationStarting += (_, e) => nav.Uri = e.Uri;
                core.WebResourceRequested += (_, e) =>
                {
                    try
                    {
                        string uri = e.Request.Uri;
                        // まずホストの検索だけで判定する（広告と関係ない大半のリクエストは、ここで終わる。
                        // 画面スレッドで全リクエストに設定の確認やページの取得をしないため）
                        if (!MatchesFilters(uri, out var request)) return;
                        string? page = currentPage();
                        bool enabled = SiteStore.AdsEnabled(SiteStore.OriginOf(page)) ?? App.Settings.Data.BlockAds;
                        if (!enabled) return;
                        // いま開こうとしているページ本体は止めない（#以降の違いは無視する）。
                        // ページがまだ決まっていないとき（最初の移動の直前など）も、ページ本体は止めない
                        if (e.ResourceContext == CoreWebView2WebResourceContext.Document
                            && (string.IsNullOrEmpty(page) || SameDocument(uri, page) || SameDocument(uri, nav.Uri))) return;
                        if (IsSameSite(request, page)) return;
                        e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
                        onBlocked();
                    }
                    catch (Exception ex) { Program.LogIgnored("AdBlock.Attach", ex); }
                };
            }
        }
    }

    private sealed class NavState { public volatile string? Uri; }
    private static readonly ConditionalWeakTable<CoreWebView2, NavState> AttachedHandlers = new();

    private static bool SameDocument(string a, string? b)
    {
        if (b == null) return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(a, UriKind.Absolute, out var ua) && Uri.TryCreate(b, UriKind.Absolute, out var ub)
            && Uri.Compare(ua, ub, UriComponents.HttpRequestUrl, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private static bool IsFilterHost(string host)
        => host.Length <= 253 && host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-');

    private static bool HasHost(HashSet<string> hosts, string host)
    {
        string current = host;
        while (true)
        {
            if (hosts.Contains(current)) return true;
            int dot = current.IndexOf('.');
            if (dot < 0) return false;
            current = current[(dot + 1)..];
        }
    }

    private static bool MatchesUrlPattern(Dictionary<string, Regex[]> patterns, string host, string url)
    {
        string current = host;
        while (true)
        {
            if (patterns.TryGetValue(current, out var candidates))
            {
                foreach (var regex in candidates)
                {
                    try { if (regex.IsMatch(url)) return true; }
                    catch (RegexMatchTimeoutException) { }
                }
            }
            int dot = current.IndexOf('.');
            if (dot < 0) return false;
            current = current[(dot + 1)..];
        }
    }

    /// <summary>この通信を止めるか。ホストのハッシュ検索を先に行い、該当ホストのURLルールだけ確認する。</summary>
    public static bool ShouldBlock(string requestUrl, string? pageUrl)
        => MatchesFilters(requestUrl, out var request) && !IsSameSite(request, pageUrl);

    /// <summary>ルール（組み込み・EasyList）に当たるか。ページとの関係（同じサイトか）は見ない。</summary>
    private static bool MatchesFilters(string requestUrl, out Uri request)
    {
        request = null!;
        if (!Uri.TryCreate(requestUrl, UriKind.Absolute, out var req)) return false;
        request = req;

        var data = Volatile.Read(ref _filterData);
        string host = request.IdnHost;

        // 例外ルールを先に確認する。許可リストもホスト検索で済むようにしている。
        // ただし $important 付きのルールは、例外ルールより優先する
        bool important = HasHost(data.ImportantHosts, host);
        if (!important && (HasHost(data.AllowedHosts, host) || MatchesUrlPattern(data.AllowedUrlPatterns, host, requestUrl)))
            return false;

        bool builtInBlock = HasHost(BuiltInDomains, host);
        bool easyListBlock = HasHost(data.BlockedHosts, host)
            || MatchesUrlPattern(data.BlockedUrlPatterns, host, requestUrl);
        return builtInBlock || easyListBlock;
    }

    private static bool IsSameSite(Uri request, string? pageUrl)
    {
        string host = request.IdnHost;
        // 同じサイト内の通信は止めない（サイト固有のAPIや画像を壊さないため）。
        if (Uri.TryCreate(pageUrl, UriKind.Absolute, out var page))
        {
            // どちらかがもう一方のサブドメインなら同じサイト（www.example.com のページから example.com へ、も含む）
            bool sameSite = host.Equals(page.IdnHost, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + page.IdnHost, StringComparison.OrdinalIgnoreCase)
                || page.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase);
            if (sameSite) return true;
        }
        return false;
    }
}
