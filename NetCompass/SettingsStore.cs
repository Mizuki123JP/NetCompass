using System.IO;
using System.Text.Json;

namespace NetCompass;

public class SettingsData
{
    public string HomeUrl { get; set; } = "https://www.bing.com/";
    public string SearchEngine { get; set; } = "Bing";
    // 新しいタブを開いたとき最初に表示するページ: "Home"=ホームページと同じ / "Blank"=空白 / "Custom"=NewTabUrl
    public string NewTabMode { get; set; } = "Home";
    public string NewTabUrl { get; set; } = "";
    public bool SaveAutofill { get; set; } = true;
    /// <summary>パスワードマネージャーを、何分操作がなかったら自動で閉じるか（0 は閉じない）</summary>
    public int PasswordIdleCloseMinutes { get; set; } = 5;
    /// <summary>WebView2（Edge）側に保存済みのパスワードを削除するか、すでに聞いた（1回だけ聞く）</summary>
    public bool EdgePasswordsAsked { get; set; }
    // ウィンドウの位置と大きさ（0 は未保存）
    public double WindowLeft { get; set; }
    public double WindowTop { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    // 「ショートカット キーのカスタマイズ」ウィンドウの大きさ（0 は未保存）
    public double KeyBindingsWinWidth { get; set; }
    public double KeyBindingsWinHeight { get; set; }
    /// <summary>一覧などのウィンドウの大きさ（ウィンドウの種類ごとに [幅, 高さ]）</summary>
    public Dictionary<string, double[]> WindowSizes { get; set; } = new();
    /// <summary>環境設定で最後に見ていた位置（2ペイン化の前の保存値。いまは使わない）</summary>
    public double SettingsScrollOffset { get; set; }
    /// <summary>環境設定のウィンドウの [左, 上, 幅, 高さ, 最大化なら1]（null は未保存）</summary>
    public double[]? SettingsWindowBounds { get; set; }
    /// <summary>環境設定で最後に見ていたカテゴリ（左の一覧の上から 0, 1, 2…）</summary>
    public int SettingsCategory { get; set; }
    public bool RestoreSession { get; set; } = true;
    /// <summary>起動時に開くタブセットの名前（空は指定なし。指定すると、前回のタブの復元の代わりにこれで始める）</summary>
    public string StartupTabSet { get; set; } = "";
    /// <summary>色のテーマ（Standard / Classic / Luna / Dark）</summary>
    public string Theme { get; set; } = "Standard";
    public double CustomThemeHue { get; set; } = 140;   // カスタムテーマの色相（0～360）
    public double CustomThemeSat { get; set; } = 0.7;   // 鮮やかさ（色相環の中心=0、外周=1）
    public bool SaveHistory { get; set; } = true;
    public bool IndexPageText { get; set; } = false;        // 開いたページの本文の先頭の一部を端末内に保存して、履歴の検索で本文も探せるようにする（既定はオフ。SaveHistory がオフのときは動かない）
    public bool BlockPopups { get; set; } = true;
    public bool BlockNotifications { get; set; } = false;   // サイトの通知の許可の求めを、確認せずにすべて断る（サイトごとの「許可」より優先）
    public string UserAgent { get; set; } = "標準";

    // ── 休止タブ・広告ブロック ──
    public bool LazyRestore { get; set; } = true;           // 起動時に復元したタブは、選ぶまで読み込まない（休止状態で並べる）
    public bool SleepTabs { get; set; } = true;             // 使っていないタブを自動で休止して、メモリを節約する
    public int SleepAfterMinutes { get; set; } = 30;        // 何分使わなかったら休止するか（1〜1440）
    public bool RestoreSleepState { get; set; } = true;     // 休止から再開するとき、スクロール位置などの状態を復元する
    public bool RestoreSleepForms { get; set; } = true;     // 休止時にフォームの入力内容も保存して復元する（パスワードなどは除外）
    public string HighlightLastColor { get; set; } = "yellow";   // 最後に使ったハイライトの色（Alt+H・「ハイライト（色）」で使う。次回起動後も覚えておく）
    public bool CopyTabsClean { get; set; } = false;         // 「すべてのタブをコピー」で、アドレスから追跡パラメータを除く
    public bool HighlightPalette { get; set; } = false;      // 文字を選んだとき、すぐ近くに色パレットを出す（ハイライト用）
    public bool BlockAds { get; set; } = true;              // 簡易広告ブロック（広告配信サーバーへの通信を止める）
    // 起動後に公式サイトのZIPリンクから新しい版を確認して知らせる
    public bool AutoCheckUpdate { get; set; } = true;       // 起動後に1回、新しいバージョンがないか確認して知らせる
    public string UpdateNoticeVersion { get; set; } = "";   // お知らせを出した（答えた）最新の版。同じ版は自動では聞かない
    // ── 匿名レポート（許可制） ──
    public bool ReportsEnabled { get; set; } = false;
    public bool ReportsAsked { get; set; } = false;
    // ── NetCompass 公式お知らせ ──
    public bool AnnouncementsEnabled { get; set; } = true;       // 公式のお知らせを自動受信する
    public bool AnnouncementToastOff { get; set; } = false;     // お知らせは受信するが、右下の通知は出さない
    public bool AnnouncementKeepRunning { get; set; } = false;  // ブラウザーのウィンドウを閉じても通知領域で受信を続ける

    // ── 詳細設定 ──
    public const string CustomName = "カスタム";
    public string CustomSearchUrl { get; set; } = "";       // 検索エンジンが「カスタム」のときのURL（{q} が検索語に置き換わる）
    public string CustomUserAgent { get; set; } = "";       // ユーザーエージェントが「カスタム」のときの文字列
    public List<string> SearchKeywords { get; set; } = new(); // 検索キーワード（アドレスバーで「y 猫」のように使う）。1行が「キーワード URL」（URL の検索語の位置に {q}）
    public int DefaultZoom { get; set; } = 100;             // 新しいタブの標準の拡大率（25〜500）
    public bool BlockExternalApps { get; set; } = false;    // 外部アプリ（mailto: など）を開く要求を常にブロックする
    public string ColorScheme { get; set; } = "Auto";       // ページの配色: Auto / Light / Dark
    public string TrackingPrevention { get; set; } = "Balanced"; // 追跡防止: None / Basic / Balanced / Strict
    public bool DevToolsEnabled { get; set; } = true;       // 開発者ツールとF12を使えるようにする
    public string NewTabPosition { get; set; } = "End";     // 新しいタブの位置: End=末尾 / Next=現在のタブの右
    public string DownloadFolder { get; set; } = "";        // 空なら標準のダウンロードフォルダー
    public bool AskDownloadLocation { get; set; } = false;  // ダウンロードのたびに保存先を尋ねる
    public bool TranslateContinue { get; set; } = true;   // 翻訳したタブでは、移動先のページも翻訳する
    public bool MiddleWheelTabSwitch { get; set; } = true;   // 中ボタンを押しながらホイールでタブを移動
    public bool FastDownload { get; set; } = true;          // 高速ダウンロード（複数の接続に分けて同時に受け取る）
    public int FastDownloadConnections { get; set; } = 8;   // 高速ダウンロードの接続の数（2・4・8・16）
    public bool ClearCookiesOnExit { get; set; } = false;   // 終了時に Cookie を削除する（次の起動時に実行）
    public bool ClearCacheOnExit { get; set; } = false;     // 終了時にキャッシュを削除する（次の起動時に実行）
    public bool ClearHistoryOnExit { get; set; } = false;   // 終了時（ウィンドウをすべて閉じたとき・終了処理）に閲覧履歴を削除する。強制終了で残った分は次の起動の最初に削除する

    // ── 翻訳（Microsoft Translator。APIキーは設定ファイルではなく、DPAPIで暗号化した別ファイルに保存する） ──
    public List<string>? ToolbarItems { get; set; }   // ツールバーの並び（null なら初期状態）
    public string TranslatorEngine { get; set; } = "microsoft";   // "microsoft" / "deepl"
    public string TranslateTarget { get; set; } = "ja";     // 翻訳先の言語コード（翻訳元は自動判定）
    public string TranslatorRegion { get; set; } = "";      // Azure のリソースのリージョン（例: japaneast。グローバルのリソースなら空欄）

    // ── クイックコマンド ──
    public List<string> RecentCommands { get; set; } = new();   // 最近実行したコマンドの識別子（新しい順。最大 QuickCommandRecentMax 件）
    public const int QuickCommandRecentMax = 8;
    public Dictionary<string, int> CommandUseCounts { get; set; } = new();   // コマンドを実行した回数（よく使う順に並べるため。最大 QuickCommandUseMax 件）
    public const int QuickCommandUseMax = 300;
    public Dictionary<string, KeyBindingEntry> KeyBindings { get; set; } = new();   // ショートカット キーのカスタマイズ（コマンドの識別子 → 割り当てたキー）

    // ── アンカー ──
    public bool AnchorAutoScroll { get; set; } = true;      // ページを開いたとき、そのページに最後に打ったアンカーの位置まで自動でスクロールする
    public bool AnchorTicks { get; set; } = true;           // スクロールバーのわきに、アンカーの目印を出す
    public int AnchorListSort { get; set; }                 // アンカー一覧の並べ替え（0: 新しい順 1: 古い順 2: 名前順 3: ページ順 4: サイト順）

    // ── MiniView ──
    public Dictionary<string, double[]> MiniViewPlacements { get; set; } = new();   // サイト（ホスト名）ごとの MiniView の位置・大きさ（左・上・幅・高さ。WPF の座標単位）
    public const int MiniViewPlacementMax = 200;
    public int MiniViewOpacity { get; set; } = 100;         // MiniView の不透明度（20〜100 %）。最後に変えた値を、次に開く MiniView にも使う

    // ── ウォッチ（ページの一部を監視して通知） ──
    public bool WatchEnabled { get; set; } = true;          // バックグラウンドで確認する
    public bool WatchSound { get; set; } = true;            // 変化を通知するとき、音も鳴らす
    public bool WatchNotify { get; set; } = true;           // 変化を通知する（全体のスイッチ。オフにすると、どの通知先にも送らず、通知履歴にも残さない）
    // 通知先（WatchNotify がオンのとき、ここでオンにした通知先へ送る。メールのパスワードと Webhook の URL は、DPAPI で暗号化した別ファイル watchnotify.key に保存する）
    public bool WatchToastEnabled { get; set; } = true;     // 通知先: 画面の右下に出る通知（トースト）
    public bool WatchEmailEnabled { get; set; } = false;    // 通知先: メール（SMTP）
    public string WatchEmailHost { get; set; } = "";
    public int WatchEmailPort { get; set; } = 587;
    public bool WatchEmailSsl { get; set; } = true;         // STARTTLS で暗号化する（465 番の暗黙の TLS には対応していない）
    public string WatchEmailUser { get; set; } = "";
    public string WatchEmailFrom { get; set; } = "";
    public string WatchEmailTo { get; set; } = "";          // 宛先（複数のときは , か ; で区切る）
    public bool WatchWebhookEnabled { get; set; } = false;  // 通知先: Webhook（Discord / Slack）
    public string WatchWebhookKind { get; set; } = "Discord";   // Discord / Slack
    public bool WatchNotifyIncludeText { get; set; } = true;    // メール・Webhook に、ページの文字（変わったところの抜粋）を含める
    public bool WatchNotifyScreenshot { get; set; } = false;    // メール・Webhook（Discord）に、変わった場所のスクリーンショットを添付する
    public bool WatchKeepRunning { get; set; } = true;      // ウィンドウをすべて閉じても、通知領域に残ってウォッチの確認を続ける（確認するウォッチがあるときだけ）
    public bool WatchTrayTip { get; set; } = false;         // ウォッチの確認のため通知領域に残るとき、案内の吹き出しを出す（既定はオフ）
    public bool WatchAutoStart { get; set; } = false;       // Windows にログインしたとき、ウィンドウを開かずに起動してウォッチの確認を始める。オンの間は「ファイル→終了」でも確認を続ける
    public bool WatchQuietHoursEnabled { get; set; } = false; // おやすみ時間中は通知だけを抑制する（確認と履歴の更新は続ける）
    public string WatchQuietStart { get; set; } = "22:00";   // おやすみ時間の開始（ローカル時刻 HH:mm）
    public string WatchQuietEnd { get; set; } = "07:00";     // おやすみ時間の終了（ローカル時刻 HH:mm）

    // 以下は WebView2 の起動時に決まるので、変更後は再起動が必要
    public string ProxyServer { get; set; } = "";           // 例: http://127.0.0.1:8080 / socks5://127.0.0.1:1080（空ならシステムの設定）
    public string Language { get; set; } = "";              // 例: ja / en-US（空なら標準）
    public string AutoplayPolicy { get; set; } = "Default"; // Default / UserGesture / Allow
    public bool DisableGpu { get; set; } = false;           // ハードウェアアクセラレーションを使わない
    // ページの規定フォント（空欄は WebView2 の標準のまま。変更は再起動後に反映される）
    public bool BlockWebRtcIp { get; set; } = false;   // WebRTC でのIPアドレス漏れを防ぐ（一部の通話サイトが使えなくなることがあります）
    public bool DisableQuic { get; set; } = false;   // QUIC（HTTP/3）を使わない（一部のサイトにつながりにくいとき用）
    public bool NavigationClickSound { get; set; } = false;   // ページを移動するときにクリック音を鳴らす
    public bool HighlightDomain { get; set; } = true;   // アドレスバーのドメインを濃く表示する
    public string StatusBarMode { get; set; } = "Show";   // ステータスバー：Show / Auto（必要な時だけ）/ Hide
    public bool SystemTitleBar { get; set; } = false;   // タイトルバーを Windows 標準のデザインにする
    public bool HideMenuBar { get; set; } = false;          // メニューバーを隠す（MetroUI 以外のテーマ）
    public bool HideMenuBarMetro { get; set; } = true;      // メニューバーを隠す（MetroUI テーマ）
    public bool ShowMenuMoreButton { get; set; } = true;   // メニューバーを隠している間、ツールバーの右端に「…」を出す
    public bool MetroMenuStagger { get; set; } = false;     // MetroUI で、隠したメニューバーを項目が順に現れる動きにする（オフはアプリバー風）
    public bool MetroFilledFileMenu { get; set; } = true;   // MetroUI テーマで「ファイル」メニューを色で塗る
    public bool MetroWin10Caption { get; set; } = false;    // MetroUI テーマの適用中は、最小化・最大化・閉じるを Windows 10 型にする
    public bool DisableSmoothScroll { get; set; } = false;   // なめらかスクロールを使わない
    public bool NoBackgroundThrottle { get; set; } = false;   // 裏のタブの処理を遅くしない（電池・CPUの使用が増えます）
    public bool DisableMediaKeys { get; set; } = false;   // キーボードのメディアキーでページの再生を操作しない
    public bool AllowZoomControl { get; set; } = true;   // Ctrl+ホイールでの拡大・縮小を使う
    public bool AllowPinchZoom { get; set; } = true;   // タッチパッド・画面のピンチで拡大・縮小する
    public bool AllowSwipeNav { get; set; } = true;   // 横スワイプで「戻る」「進む」を使う（タッチ操作）
    public string FontStandard { get; set; } = "";          // 標準フォント
    public string FontSerif { get; set; } = "";             // Serif フォント
    public string FontSansSerif { get; set; } = "";         // Sans Serif フォント
    public string FontFixed { get; set; } = "";             // 固定幅フォント
    public string FontMath { get; set; } = "";              // 数式（数字）フォント
    // フォントの強制（サイト側が指定した font-family を無効にして、このフォントで表示する。変更はすぐ反映される）
    public bool ForceFontEnabled { get; set; } = false;
    public string ForceFontName { get; set; } = "";
    public bool ForceFontKeepCode { get; set; } = true;     // コード・固定幅（code・pre など）は、サイト側の指定のままにする

    // ── 多段タブ（初期状態はオフ。一度オンにすると、設定は保存されて次回以降も引き継がれる） ──
    public bool MultiRowTabs { get; set; } = false;
    public bool DoubleClickCloseTab { get; set; } = false;   // タブのダブルクリックで閉じる
    public bool TabDragAnimation { get; set; } = false;      // タブのドラッグ中に、ほかのタブがよけるアニメーション（MetroUI 以外のテーマ）
    public bool TabDragAnimationMetro { get; set; } = true;   // 同じく、MetroUI テーマ
    public int MaxTabRows { get; set; } = 3;              // 最大段数（2〜10）
    public int TabWidth { get; set; } = 150;              // タブの幅（80〜300）
    public int TabMinWidth { get; set; } = 80;            // 段数が上限を超えたときに細くする下限（60〜TabWidth）
    public bool StretchTabs { get; set; } = true;         // 満杯の段のタブを幅いっぱいに広げる
    public bool SelectedRowToBottom { get; set; } = false; // 選択したタブのある段を一番下に回す

    // ── リーダーモード ──
    public string ReaderTheme { get; set; } = "Sepia";          // Light / Sepia / Gray / Dark / Black / Custom
    public string ReaderBg { get; set; } = "#FAF7F0";           // 配色が「カスタム」のときの背景色
    public string ReaderFg { get; set; } = "#2B2B2B";           // 配色が「カスタム」のときの文字色
    public string ReaderFont { get; set; } = "Mincho";          // Mincho / Gothic / Meiryo / UD / Custom
    public string ReaderCustomFont { get; set; } = "";          // 書体が「指定したフォント」のときのフォント名
    public int ReaderFontSize { get; set; } = 18;               // 文字の大きさ（12〜40 px）
    public int ReaderLineHeight { get; set; } = 180;            // 行間（120〜260 %）
    public int ReaderWidth { get; set; } = 38;                  // 1行の文字数（20〜80）
    public int ReaderParagraphSpacing { get; set; } = 100;      // 段落の間隔（0〜300 %。100 で1文字分）
    public string ReaderAlign { get; set; } = "Justify";        // Justify / Left
    public bool ReaderIndent { get; set; } = false;             // 段落の先頭を1文字下げる
    public bool ReaderVertical { get; set; } = false;           // 縦書きで表示する
    public bool ReaderShowImages { get; set; } = true;
    public bool ReaderShowLinks { get; set; } = true;
    public bool ReaderShowMeta { get; set; } = true;            // サイト名・著者・日付・読了時間
    public int ReaderSpeechRate { get; set; } = 100;            // 読み上げの速さ（50〜200 %）
    public bool ReaderShowButton { get; set; } = true;          // アドレスバーにボタンを出す
    public List<string> ReaderAutoHosts { get; set; } = new();  // 常にリーダーモードで開くサイト（ホスト名）

    private static string NormalizeClock(string? value, string fallback)
    {
        var s = (value ?? "").Trim();
        return TimeSpan.TryParseExact(s, @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && parsed >= TimeSpan.Zero && parsed < TimeSpan.FromDays(1) ? s : fallback;
    }

    /// <summary>範囲外の値（手で書き換えた settings.json など）を、使える範囲に直す</summary>
    /// <summary>プロキシの指定として使える文字だけか（空も可）。空白・引用符は、起動引数の区切りになるので許さない</summary>
    public static bool IsSafeProxy(string value)
        => System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9.:/\[\]=;_\-]*\z");

    /// <summary>言語の指定（ja、en-US、ja,en など）として使える文字だけか（空も可）</summary>
    public static bool IsSafeLanguage(string value)
        => System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9,\-]{0,100}\z");

    public void Normalize()
    {
        WatchQuietStart = NormalizeClock(WatchQuietStart, "22:00");
        WatchQuietEnd = NormalizeClock(WatchQuietEnd, "07:00");
        if (WatchQuietStart == WatchQuietEnd) WatchQuietHoursEnabled = false;
        WatchEmailHost = (WatchEmailHost ?? "").Trim();
        WatchEmailUser = (WatchEmailUser ?? "").Trim();
        WatchEmailFrom = (WatchEmailFrom ?? "").Trim();
        WatchEmailTo = (WatchEmailTo ?? "").Trim();
        if (WatchEmailHost.Length > 255) WatchEmailHost = WatchEmailHost[..255];
        if (WatchEmailUser.Length > 255) WatchEmailUser = WatchEmailUser[..255];
        if (WatchEmailFrom.Length > 255) WatchEmailFrom = WatchEmailFrom[..255];
        if (WatchEmailTo.Length > 1000) WatchEmailTo = WatchEmailTo[..1000];
        WatchEmailPort = Math.Clamp(WatchEmailPort, 1, 65535);
        if (WatchWebhookKind is not ("Discord" or "Slack")) WatchWebhookKind = "Discord";
        if (StatusBarMode is not ("Show" or "Auto" or "Hide")) StatusBarMode = "Show";
        if (!ReaderScript.Themes.Any(t => t.Key == ReaderTheme)) ReaderTheme = "Sepia";
        if (!ReaderScript.Fonts.Any(f => f.Key == ReaderFont)) ReaderFont = "Mincho";
        if (ReaderAlign is not ("Justify" or "Left")) ReaderAlign = "Justify";
        if (!ReaderScript.IsHex(ReaderBg)) ReaderBg = "#FAF7F0";
        if (!ReaderScript.IsHex(ReaderFg)) ReaderFg = "#2B2B2B";
        ReaderCustomFont = ReaderScript.CleanFontName(ReaderCustomFont);
        ReaderFontSize = Math.Clamp(ReaderFontSize, 12, 40);
        ReaderLineHeight = Math.Clamp(ReaderLineHeight, 120, 260);
        ReaderWidth = Math.Clamp(ReaderWidth, 20, 80);
        ReaderParagraphSpacing = Math.Clamp(ReaderParagraphSpacing, 0, 300);
        ReaderSpeechRate = Math.Clamp(ReaderSpeechRate, 50, 200);
        ReaderAutoHosts = (ReaderAutoHosts ?? new())
            .Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim().ToLowerInvariant())
            .Distinct().Take(500).ToList();

        MaxTabRows = Math.Clamp(MaxTabRows, 2, 10);
        TabWidth = Math.Clamp(TabWidth, 80, 300);
        TabMinWidth = Math.Clamp(TabMinWidth, 60, TabWidth);
        DefaultZoom = Math.Clamp(DefaultZoom, 25, 500);
        MiniViewOpacity = Math.Clamp(MiniViewOpacity, 20, 100);
        SleepAfterMinutes = Math.Clamp(SleepAfterMinutes, 1, 1440);
        PasswordIdleCloseMinutes = Math.Clamp(PasswordIdleCloseMinutes, 0, 1440);
        FastDownloadConnections = Math.Clamp(FastDownloadConnections, 2, 16);
        RecentCommands = (RecentCommands ?? new())
            .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().Take(QuickCommandRecentMax).ToList();
        CommandUseCounts = (CommandUseCounts ?? new())
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value > 0)
            .OrderByDescending(kv => kv.Value).Take(QuickCommandUseMax)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        MiniViewPlacements = (MiniViewPlacements ?? new())
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value is { Length: 4 } v && v.All(double.IsFinite) && v[2] >= 100 && v[3] >= 60)
            .Take(MiniViewPlacementMax).ToDictionary(kv => kv.Key, kv => kv.Value);
        KeyBindings = (KeyBindings ?? new())
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
            .ToDictionary(kv => kv.Key, kv => new KeyBindingEntry
            {
                Keys = KeyBindingStore.NormalizeList(kv.Value.Keys),
                Default = KeyBindingStore.NormalizeList(kv.Value.Default),
            });
        KeyBindingStore.Invalidate();
        if (string.IsNullOrWhiteSpace(HomeUrl)) HomeUrl = "https://www.bing.com/";
        if (string.IsNullOrWhiteSpace(SearchEngine)) SearchEngine = "Bing";
        if (NewTabMode is not ("Home" or "Blank" or "Custom")) NewTabMode = "Home";
        NewTabUrl ??= "";
        if (string.IsNullOrWhiteSpace(Theme)) Theme = "Standard";
        CustomSearchUrl ??= ""; CustomUserAgent ??= ""; DownloadFolder ??= "";
        SearchKeywords = KeywordSearch.Clean(SearchKeywords);   // settings.json を手で書き換えて、形式の正しくない行や null が入っても取り除く
        // settings.json を手で書き換えて null や知らない名前になっても、標準に戻す（SettingsStore.Agents は辞書なので null で例外になる）
        if (string.IsNullOrWhiteSpace(UserAgent) || (UserAgent != CustomName && !SettingsStore.AgentNames.Contains(UserAgent))) UserAgent = "標準";
        // どちらも WebView2 の起動引数になるので、空白や引用符を含む値（別の引数を足せる値）は捨てる
        ProxyServer = (ProxyServer ?? "").Trim();
        if (!IsSafeProxy(ProxyServer)) ProxyServer = "";
        Language = (Language ?? "").Trim();
        if (!IsSafeLanguage(Language)) Language = "";
        if (TranslatorEngine != "deepl" && TranslatorEngine != "gas") TranslatorEngine = "microsoft";
        if (!TranslationLanguages.IsKnown(TranslateTarget)) TranslateTarget = "ja";
        TranslatorRegion = (TranslatorRegion ?? "").Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(TranslatorRegion, @"^[A-Za-z0-9\-]{0,40}$")) TranslatorRegion = "";
        if (ColorScheme is not ("Auto" or "Light" or "Dark")) ColorScheme = "Auto";
        if (TrackingPrevention is not ("None" or "Basic" or "Balanced" or "Strict")) TrackingPrevention = "Balanced";
        if (NewTabPosition is not ("End" or "Next")) NewTabPosition = "End";
        if (AutoplayPolicy is not ("Default" or "UserGesture" or "Allow")) AutoplayPolicy = "Default";
        FontStandard = FontPrefs.Clean(FontStandard); FontSerif = FontPrefs.Clean(FontSerif);
        FontSansSerif = FontPrefs.Clean(FontSansSerif); FontFixed = FontPrefs.Clean(FontFixed);
        FontMath = FontPrefs.Clean(FontMath);
        ForceFontName = FontPrefs.Clean(ForceFontName);
    }
}

public class SettingsStore
{
    private static readonly Dictionary<string, string> Engines = new()
    {
        ["Bing"] = "https://www.bing.com/search?q={q}",
        ["Google"] = "https://www.google.com/search?q={q}",
        ["Yahoo! JAPAN"] = "https://search.yahoo.co.jp/search?p={q}",
        ["DuckDuckGo"] = "https://duckduckgo.com/?q={q}",
    };
    public static IEnumerable<KeyValuePair<string, string>> EngineTemplates => Engines;
    public static IEnumerable<string> EngineNames => Engines.Keys.Append(SettingsData.CustomName);

    // ユーザーエージェント（別のブラウザーとして名乗る「なりすまし」ができる）。null は WebView2 の標準のまま。
    // {chrome} は WebView2 の Chromium のメジャー番号、{edge} は Edge のバージョンに置き換える（実際の版に追従させるため）。
    private const string FirefoxVersion = "140";   // Firefox の版（古くなったらここだけ更新する）
    private static readonly Dictionary<string, string?> Agents = new()
    {
        ["標準"] = null,
        ["Chrome (Windows)"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{chrome}.0.0.0 Safari/537.36",
        ["Edge (Windows)"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{chrome}.0.0.0 Safari/537.36 Edg/{edge}",
        ["Firefox (Windows)"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:" + FirefoxVersion + ".0) Gecko/20100101 Firefox/" + FirefoxVersion + ".0",
        ["Safari (Mac)"] = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Safari/605.1.15",
        ["Chrome (Android)"] = "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{chrome}.0.0.0 Mobile Safari/537.36",
        ["iPhone"] = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Mobile/15E148 Safari/604.1",
        ["iPad"] = "Mozilla/5.0 (iPad; CPU OS 18_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.6 Mobile/15E148 Safari/604.1",
        ["Internet Explorer 8"] = "Mozilla/4.0 (compatible; MSIE 8.0; Windows NT 6.1; Trident/4.0)",
        ["Firefox 3.6"] = "Mozilla/5.0 (Windows; U; Windows NT 6.1; ja; rv:1.9.2) Gecko/20100115 Firefox/3.6",
    };
    public static IEnumerable<string> AgentNames => Agents.Keys.Append(SettingsData.CustomName);

    /// <summary>
    /// 実際に使うユーザーエージェント文字列を作る。baseUa は WebView2 の標準の文字列。
    /// 「標準」は baseUa のまま（Edg/ も Chrome/ も残る）、プリセットは {chrome} などを baseUa の実際の版で埋める。
    /// 「カスタム」以外は、末尾に「NetCompass/バージョン」を付ける。何も指定がなければ null。
    /// </summary>
    public string? BuildUserAgent(string? baseUa)
    {
        string? ua;
        var agentName = Data.UserAgent ?? "標準";
        if (agentName == SettingsData.CustomName)
        {
            // カスタムは利用者が書いた文字列をそのまま使う
            return string.IsNullOrWhiteSpace(Data.CustomUserAgent) ? null : Data.CustomUserAgent.Trim();
        }
        if (Agents.TryGetValue(agentName, out var preset) && preset != null)
            ua = ExpandAgent(preset, baseUa);
        else
            ua = string.IsNullOrWhiteSpace(baseUa) ? null : baseUa.Trim();
        if (ua == null) return null;
        if (!ua.Contains("NetCompass", StringComparison.OrdinalIgnoreCase))
            ua += " NetCompass/" + AboutWindow.AppVersion.TrimStart('v', 'V');
        return ua;
    }

    private static string ExpandAgent(string template, string? baseUa)
    {
        string chrome = "130", edge = "130.0.0.0";
        if (!string.IsNullOrEmpty(baseUa))
        {
            var m = System.Text.RegularExpressions.Regex.Match(baseUa, @"Chrome/(\d+)");
            if (m.Success) { chrome = m.Groups[1].Value; edge = chrome + ".0.0.0"; }
            var e = System.Text.RegularExpressions.Regex.Match(baseUa, @"Edg/([\d.]+)");
            if (e.Success) edge = e.Groups[1].Value;
        }
        return template.Replace("{chrome}", chrome).Replace("{edge}", edge);
    }

    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "settings.json");

    public SettingsData Data { get; private set; } = new();

    // 保存は一時ファイル経由（途中で終了しても settings.json が壊れない）で、バックグラウンドで行う
    private readonly DeferredJsonWriter<SettingsData> _writer;

    public SettingsStore()
    {
        _writer = new DeferredJsonWriter<SettingsData>(
            _path, Snapshot, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(3));
        try
        {
            if (File.Exists(_path))
            {
                var d = JsonSerializer.Deserialize<SettingsData>(JsonFile.ReadAllText(_path));
                if (d != null) Data = d;
            }
        }
        catch (Exception ex) { JsonFile.Quarantine(_path, ex); }
        Data.Normalize();
    }

    /// <summary>新しいタブで最初に開くURL</summary>
    public string NewTabTarget => Data.NewTabMode switch
    {
        "Blank" => "about:blank",
        "Custom" when !string.IsNullOrWhiteSpace(Data.NewTabUrl) => Data.NewTabUrl.Trim(),
        _ => Data.HomeUrl,
    };

    public string SearchTemplate
    {
        get
        {
            if (Data.SearchEngine == SettingsData.CustomName && Data.CustomSearchUrl.Contains("{q}"))
                return Data.CustomSearchUrl.Trim();
            return Engines.TryGetValue(Data.SearchEngine, out var t) ? t : Engines["Bing"];
        }
    }

    /// <summary>すべての設定を初期値に戻す</summary>
    public void Reset()
    {
        Data = new SettingsData();
        Save();
        WatchAutoStart.Apply(false);   // ログイン時の自動起動の登録も解除する
    }

    /// <summary>設定を保存する（UIスレッドから呼ぶ）。書き込みは一時ファイル経由でバックグラウンドで行い、待たない</summary>
    public void Save()
    {
        try
        {
            Data.Normalize();
            _writer.Now();
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("SettingsStore.Save", ignoredEx1); }
    }

    /// <summary>終了時用: 溜まっている保存を書き終えるまで待つ</summary>
    public void Flush() => _writer.Flush();

    /// <summary>保存する内容の複製（以後の変更の影響を受けない）</summary>
    private SettingsData Snapshot() =>
        JsonSerializer.Deserialize<SettingsData>(JsonSerializer.Serialize(Data)) ?? new SettingsData();
}
