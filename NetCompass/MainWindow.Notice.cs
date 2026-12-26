using System.Windows;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>失敗とブロックのお知らせは、ステータスバーを隠していても気づけるように、ツールバーの下の帯にも出す</summary>
public partial class MainWindow
{
    private string? _blockedPopupOrigin;   // 直前にブロックしたポップアップのサイト（帯に出すときに使う）
    private string? _noticeOrigin;         // 帯の「このサイトは許可」の対象
    private DispatcherTimer? _noticeTimer;

    private void ShowNoticeIfImportant(string text)
    {
        var origin = _blockedPopupOrigin;
        _blockedPopupOrigin = null;
        if (text.StartsWith("広告を", StringComparison.Ordinal)) return;   // 広告ブロックの件数は、いつもの表示だけ
        if (!new[] { "できません", "失敗", "開けません", "付けられません", "ブロックしました" }.Any(text.Contains)) return;
        if (WindowStyle == WindowStyle.None && WindowState == WindowState.Maximized) return;   // 全画面中は出さない
        NoticeText.Text = text;
        NoticeText.ToolTip = text;
        _noticeOrigin = IsStealth ? null : origin;   // Stealth では、サイトの設定を残さない
        NoticeAllowBtn.Visibility = string.IsNullOrEmpty(_noticeOrigin) ? Visibility.Collapsed : Visibility.Visible;
        NoticeBar.Visibility = Visibility.Visible;
        if (_noticeTimer == null)
        {
            _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _noticeTimer.Tick += (_, _) => HideNotice();
        }
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private void HideNotice()
    {
        _noticeTimer?.Stop();
        NoticeBar.Visibility = Visibility.Collapsed;
    }

    private void NoticeClose_Click(object s, RoutedEventArgs e) => HideNotice();

    private void NoticeAllow_Click(object s, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_noticeOrigin))
        {
            SiteStore.SetPopups(_noticeOrigin, true);
            StatusText.Text = "このサイトのポップアップを許可しました。もう一度操作してください";
        }
        HideNotice();
    }

    private void CopyTitleUrlFormat_Click(object s, RoutedEventArgs e) => CopyPageLink(_current, App.Settings.Data.CopyTabsClean);

    private void CopyUrlFormat_Click(object s, RoutedEventArgs e)
    {
        if (_current == null) return;
        var url = TabAddress(_current);
        if (App.Settings.Data.CopyTabsClean) { CopyCleanUrl(url); return; }
        if (string.IsNullOrEmpty(url)) return;
        try { Clipboard.SetDataObject(url, true); StatusText.Text = "URLをコピーしました"; }
        catch (Exception ex) { Program.LogIgnored("MainWindow.CopyUrlFormat", ex); StatusText.Text = "URLをコピーできませんでした"; }
    }
}
