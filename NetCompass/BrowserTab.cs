using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;

namespace NetCompass;

/// <summary>1つのタブの情報（タイトル・アイコン・実際のWebView2）</summary>
public class BrowserTab : INotifyPropertyChanged
{
    internal List<(Microsoft.Web.WebView2.Core.CoreWebView2 Core, Microsoft.Web.WebView2.Core.CoreWebView2Frame Frame)> Frames { get; } = new();
    public WebView2 WebView { get; private set; }

    private string _title = "新しいタブ";
    private ImageSource? _favicon;
    private bool _isSelected;

    public bool IsLoading { get; set; }
    /// <summary>検索ボックスに入力していた文字（タブごとに持つ。ほかのタブに切り替えても引き継がれないように）</summary>
    public string SearchText { get; set; } = "";
    public string DefaultUserAgent { get; set; } = "";

    /// <summary>Stealth ウィンドウのタブ（履歴・セッション・Cookie などを残さない）</summary>
    public bool IsStealth { get; init; }
    /// <summary>アプリ（PWA）のウィンドウのページなら、そのウィンドウ（MiniView の戻り先）</summary>
    public WebAppWindow? AppHost { get; set; }
    /// <summary>Stealth の案内ページを表示している間（アドレス欄を空にする）</summary>
    public bool ShowingStealthStart { get; set; }
    /// <summary>NetCompass ポータル（netcompass://newtab）を表示している間（アドレス欄にはこのアドレスを出す）</summary>
    public bool ShowingPortal { get; set; }
    /// <summary>いまのページ（ドキュメント）に、メモ／ハイライトの仕組みを入れ済みか。新しいページの読み込み開始（ContentLoading）で false に戻す</summary>
    public bool MemoLive { get; set; }
    public bool HighlightLive { get; set; }
    /// <summary>いまのページを全体翻訳した状態か（右クリックのたびにページへ問い合わせないための印。新しいページの読み込み開始で false）</summary>
    public bool PageTranslated { get; set; }
    public bool TranslateContinues { get; set; }   // このタブでは、次のページも続けて翻訳する
    public int TranslateSeq;   // 読み込みの世代（古いページの予約を捨てる）
    public DateTime LastPortalShown { get; set; }

    // ── サイトごとの拡大率 ──
    /// <summary>いまの拡大率を決めたサイト（オリジン）。同じサイト内の移動では、拡大率を変えない</summary>
    public string ZoomOrigin { get; set; } = "";
    /// <summary>NetCompass 自身が設定した拡大率（ユーザーの操作と区別して、サイトごとの記憶に残さないため）</summary>
    public double? ProgrammaticZoom { get; set; }

    /// <summary>ページの window.open() で開かれたタブ（開いた側とつながっていて、window.close() で閉じられる）</summary>
    public bool OpenedByScript { get; set; }

    /// <summary>「もう一度ダウンロード」用に開いたタブ（ダウンロードが始まったら、空のままなら閉じる）</summary>
    public bool CloseAfterDownload { get; set; }

    // 読み込みに失敗したときのURL（独自エラー画面を表示している間だけ入る）
    public string? ErrorUrl { get; set; }
    public bool NavigatingToError { get; set; }
    /// <summary>表示中の内部ページ名（about など）。新しいタブのポータルは null</summary>
    public string? InternalPage { get; set; }
    public string? LastInternalUrl { get; set; }
    /// <summary>自動更新の間隔（秒）。0 はしない</summary>
    public int AutoRefreshSeconds { get; set; }
    public System.Windows.Threading.DispatcherTimer? AutoRefreshTimer { get; set; }
    /// <summary>最後に失敗した文書の読み込みの詳しいエラー（net::ERR_…）と、その時刻</summary>
    public (string Code, DateTime At) LastNetError { get; set; }
    /// <summary>最後にダウンロードが始まった時刻（ダウンロード開始に伴う読み込み中断をエラー扱いにしないため）</summary>
    public DateTime LastDownloadStarted { get; set; } = DateTime.MinValue;
    /// <summary>開始の準備中（高速ダウンロードの確認・保存先の指定）のダウンロードの数。0 より大きい間は WebView2 を残す</summary>
    public int StartingDownloads { get; set; }
    /// <summary>最後に外部アプリを開く確認が出た時刻</summary>
    public DateTime LastExternalLaunch { get; set; } = DateTime.MinValue;
    /// <summary>最後にページ移動が始まった時刻</summary>
    public DateTime NavStartedAt { get; set; } = DateTime.MinValue;

    // 読み込みバーの状態（0〜100）
    public double Progress { get; set; }
    public double Target { get; set; }
    public double BarOpacity { get; set; }
    public bool Finishing { get; set; }

    /// <summary>閉じたタブを元の位置へ戻すための目印</summary>
    public object Key { get; set; } = new();
    /// <summary>このタブを開いた元のタブの Key（閉じたときに戻る先）</summary>
    public object? OpenerKey { get; set; }
    /// <summary>いまのページの「戻る」側の履歴（閉じたタブの開き直し用）</summary>
    internal List<SavedHistoryEntry> LiveBackHistory { get; set; } = new();
    /// <summary>MiniView に出す前の位置と、その時のウィンドウ</summary>
    internal (object Window, object Place)? MiniViewReturn { get; set; }

    public BrowserTab(WebView2 webView) => WebView = webView;

    /// <summary>このタブの WebView2 のイベントを受け持っているウィンドウ（MiniView から戻ると、戻った先のウィンドウに替わる）</summary>
    public MainWindow? HostWindow { get; set; }

    /// <summary>このタブの WebView2 のイベントを、いま有効に受け持っている WireCore の印（古い WireCore のイベント処理を無効にする）</summary>
    public object? WireToken { get; set; }
    /// <summary>いまのウィンドウがつないだイベント処理を外す操作（別のウィンドウへ移すときに使う）</summary>
    internal List<Action> Unwire { get; } = new();
    internal HashSet<Microsoft.Web.WebView2.Core.CoreWebView2Frame> PwFramesAlive { get; } = new();     // スクリプトからの通知が届いた iframe
    internal HashSet<Microsoft.Web.WebView2.Core.CoreWebView2Frame> PwFramesPolling { get; } = new();   // NetCompass 側から読み取っている iframe
    /// <summary>パスワード用スクリプトの登録。終わるまで最初のページを開かない</summary>
    public Task PasswordHook { get; set; } = Task.CompletedTask;

    /// <summary>MiniView に表示している間（MiniView 側がダウンロードなどを受け持つ）</summary>
    public bool InMiniView { get; set; }
    /// <summary>アンカーの自動スクロールを済ませた（または、アンカーを開いて任せた）ページ。同じページの再読み込み・ページ内の移動では、もう一度動かさない</summary>
    public string? AnchorAutoKey { get; set; }

    /// <summary>休止・再開のとき、WebView2 を入れ替える</summary>
    public void ReplaceWebView(WebView2 webView) => WebView = webView;

    // ── 休止タブ ──
    private bool _isSleeping;
    /// <summary>休止中（WebView2 を破棄していて、選ぶと読み込み直す）</summary>
    public bool IsSleeping
    {
        get => _isSleeping;
        set { _isSleeping = value; OnChanged(); }
    }
    /// <summary>WebView2 の準備中（この間は休止しない）</summary>
    public bool Initializing { get; set; }
    /// <summary>ページがまだ読み込まれていない間（休止中・再開中）の、このタブのURL</summary>
    /// <summary>最後に読めたページのURL（WebView2 が使えなくなったあとのタブの保存用）</summary>
    public string? LastKnownUrl { get; set; }
    public string? PendingUrl { get; set; }
    /// <summary>休止処理の途中（状態取得中の二重休止を防ぐ）</summary>
    public bool Sleeping { get; set; }
    /// <summary>休止する前の拡大率（再開したときに戻す。0 は記録なし）</summary>
    public double SavedZoom { get; set; }
    /// <summary>休止する前のスクロール位置・フォーム入力などの状態（JSON）</summary>
    public string? SavedStateJson { get; set; }
    /// <summary>SavedStateJson を取得したページのURL（別ページへリダイレクトされたときは復元しない）</summary>
    public string? SavedStateUrl { get; set; }
    /// <summary>
    /// 休止する前の「戻る」側の履歴（古い順。URL とタイトルだけ。メモリ上だけで持ち、アプリを終了すると消える）。
    /// 休止して再開すると WebView2 の「戻る」の履歴は空になるので、その代わりに一覧で確認して移動できるようにする
    /// </summary>
    public List<SavedHistoryEntry> SavedBackHistory { get; set; } = new();
    /// <summary>最後に表示していた時刻（使っていないタブを休止する判断に使う）</summary>
    public DateTime LastActive { get; set; } = DateTime.UtcNow;

    // ── 広告ブロック ──
    /// <summary>現在のページでブロックした通信の数</summary>
    public int BlockedCount { get; set; }
    /// <summary>メインフレームの移動先（広告ブロックが、ページ本体の移動を止めないために使う）</summary>
    public string MainNavUri { get; set; } = "";

    public string Title
    {
        get => _title;
        set { _title = value; OnChanged(); }
    }

    public ImageSource? Favicon
    {
        get => _favicon;
        set { _favicon = value; OnChanged(); }
    }

    // ── タブグループ ──
    private TabGroup? _group;
    private bool _isGroupFirst, _isGroupHidden, _isGroupHeaderCollapsed;
    /// <summary>所属するタブグループ（無ければ null）</summary>
    public TabGroup? Group { get => _group; set { if (_group == value) return; _group = value; OnChanged(); OnChanged(nameof(IsGrouped)); } }
    public bool IsGrouped => _group != null;
    /// <summary>グループの先頭のタブ（名前の見出しを出す）</summary>
    public bool IsGroupFirst { get => _isGroupFirst; set { if (_isGroupFirst == value) return; _isGroupFirst = value; OnChanged(); } }
    /// <summary>グループが折りたたまれていて、タブバーから隠れている</summary>
    public bool IsGroupHidden { get => _isGroupHidden; set { if (_isGroupHidden == value) return; _isGroupHidden = value; OnChanged(); } }
    /// <summary>折りたたまれたグループの先頭（見出しだけを出す）</summary>
    public bool IsGroupHeaderCollapsed { get => _isGroupHeaderCollapsed; set { if (_isGroupHeaderCollapsed == value) return; _isGroupHeaderCollapsed = value; OnChanged(); } }

    private bool _isPlayingAudio;
    /// <summary>このタブのページが、いま音を出している（タブにスピーカーを出す）</summary>
    public bool IsPlayingAudio
    {
        get => _isPlayingAudio;
        set { if (_isPlayingAudio == value) return; _isPlayingAudio = value; OnChanged(); }
    }

    private bool _isMuted;
    /// <summary>このタブの音を消している（休止して作り直しても、ミュートは引き継ぐ）</summary>
    /// <summary>「選択して要素を非表示」のモード中か（このあいだだけ、ページからの非表示の通知を受け付ける）</summary>
    public bool HidePicking { get; set; }

    public bool IsMuted
    {
        get => _isMuted;
        set { if (_isMuted == value) return; _isMuted = value; OnChanged(); }
    }

    private bool _isNavLocked;
    /// <summary>ナビゲーションロック中（リンクをクリックしても移動せず、新しいタブで開く）</summary>
    public bool IsNavLocked
    {
        get => _isNavLocked;
        set { if (_isNavLocked == value) return; _isNavLocked = value; OnChanged(); }
    }

    private bool _isProtected;
    private bool _isPinned;
    private bool _protectedBeforePin;
    /// <summary>保護されたタブは、誤って閉じないように閉じられなくなる（ピン留め中は常に保護され、外せない）</summary>
    public bool IsProtected
    {
        get => _isProtected;
        set { _isProtected = value || _isPinned; OnChanged(); }
    }

    /// <summary>ピン留めされたタブ（左端に小さく固定。閉じる ボタンは無く、自動的に保護される）</summary>
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value) return;
            _isPinned = value;
            if (value) { _protectedBeforePin = _isProtected; _isProtected = true; }
            else _isProtected = _protectedBeforePin;   // ピン留めの前から保護していたなら、保護は残す
            OnChanged();
            OnChanged(nameof(IsProtected));
        }
    }

    /// <summary>ピン留めする前の保護の状態（セッションに保存して、解除したときに元へ戻すため）</summary>
    public bool ProtectedBeforePin => _isPinned ? _protectedBeforePin : _isProtected;

    /// <summary>タブセットのピン留めとして開いたときの、タブセット側のURL（そうでなければ null）</summary>
    public string? PinSetUrl { get; set; }

    /// <summary>リーダーモードで表示中（ページ側からの通知で切り替わる）</summary>
    public bool ReaderOn { get; set; }

    /// <summary>最初の読み込みが終わったら、1回だけリーダーモードにする（「あとで読む」から「リーダーモードで開く」で開いたタブ）</summary>
    public bool ReaderOnLoad { get; set; }

    private bool _isInSplit;
    /// <summary>分割表示の組に入っている（タブに目印を出す）</summary>
    public bool IsInSplit
    {
        get => _isInSplit;
        set { if (_isInSplit == value) return; _isInSplit = value; OnChanged(); }
    }

    private bool _isMultiSelected;
    /// <summary>「同じサイトのタブを選択」で選ばれたタブ（現在のタブを示す IsSelected とは別に持つ）</summary>
    public bool IsMultiSelected
    {
        get => _isMultiSelected;
        set { _isMultiSelected = value; OnChanged(); }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; OnChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>休止前の履歴の1件分（URL とタイトルだけ）</summary>
public sealed record SavedHistoryEntry(string Url, string Title);
