namespace NetCompass;

/// <summary>
/// 最大化・元に戻すボタンのメニュー（SnapFlyout）に入れる「MiniViewで表示」。
/// ピン留め・休止中のタブなど、MiniView にできないときは、押せない表示にして理由を出す
/// </summary>
public partial class MainWindow
{
    /// <summary>MiniView にできない理由。できるときは null</summary>
    internal string? CaptionMiniViewBlocked()
    {
        var tab = _current;
        return tab == null ? "表示するタブがありません"
            : tab.IsPinned ? "ピン留めされたタブは表示できません"
            : tab.IsSleeping || tab.Initializing || tab.WebView.CoreWebView2 == null ? "休止中・準備中のタブは表示できません"
            : null;
    }

    internal void CaptionOpenMiniView()
    {
        if (_current != null) OpenMiniView(_current);
    }
}
