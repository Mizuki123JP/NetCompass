using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NetCompass;

/// <summary>
/// ダウンロード1件分（ダウンロード画面の1行）の共通の土台。
/// 実体は2種類：WebView2 標準のダウンロード（WebViewDownloadItem）と、複数の接続に分けて同時に受け取る高速ダウンロード（FastDownloadItem）
/// </summary>
public abstract class DownloadItem : INotifyPropertyChanged
{
    /// <summary>ダウンロード中のファイルにつける拡張子。完了するまでは「名前.zip.ncdownload」として保存し、終わったら本来の名前に戻す</summary>
    public const string WorkExt = ".ncdownload";

    /// <summary>ダウンロード元の URL（WebView2 を破棄したあとも読めるよう、開始時に控えておく）</summary>
    public string SourceUri { get; protected set; } = "";
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    /// <summary>重ねて来た同じ通知かを見分けるための、内容の手がかり（名前の指定・種類・大きさ）</summary>
    public string Signature { get; set; } = "";
    /// <summary>Stealth ウィンドウで始まったダウンロード（Stealth をすべて閉じると、一覧から消える）</summary>
    public bool IsStealth { get; init; }
    /// <summary>このダウンロードを始めたタブ（BrowserTab）。持ち主の WebView2 を、ダウンロード中に破棄しないために使う</summary>
    public object? OwnerTab { get; init; }
    /// <summary>このダウンロードを始めたタブ。同じタブからの重複した通知を見分けるのに使う。高速ダウンロードでは、受信中にタブの WebView2 を残すかの判定にも使う</summary>
    public object? StartedFrom { get; init; }

    public abstract string FilePath { get; }
    public abstract string TargetPath { get; }
    public abstract string FileName { get; }
    public abstract string From { get; }
    public abstract bool InProgress { get; }
    public abstract bool IsCompleted { get; }
    public abstract bool IsFinalizing { get; }
    public abstract bool IsInterrupted { get; }
    public abstract bool IsPaused { get; }
    public abstract bool IsResuming { get; }
    public abstract bool CanPause { get; }
    public abstract bool CanResume { get; }
    public abstract bool CanCancel { get; }
    public abstract bool CanOpen { get; }
    public abstract long BytesReceived { get; }
    public abstract long TotalBytes { get; }
    public abstract bool Indeterminate { get; }
    public abstract double Progress { get; }
    public abstract string Status { get; }

    public abstract void Pause();
    public abstract void Resume();
    public abstract void Cancel();

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
