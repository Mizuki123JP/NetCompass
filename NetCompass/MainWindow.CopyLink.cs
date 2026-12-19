using System.Windows;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── タイトルとURLをコピー（追跡パラメータを除くこともできる） ─────────

    /// <summary>ページのタイトルとアドレスを、「タイトル（改行）アドレス」の2行でクリップボードにコピーする。
    /// clean が true のときは、アドレスから追跡パラメータを除く。クリップボードに入れるだけで、通信はしない</summary>
    private void CopyPageLink(BrowserTab? tab, bool clean)
    {
        var url = tab != null ? TabAddress(tab) : null;
        if (string.IsNullOrWhiteSpace(url) || PortalPage.IsPortal(url)
            || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "コピーできるアドレスがありません";
            return;
        }

        int removed = 0;
        if (clean) (url, removed) = UrlCleaner.Clean(url);

        var title = OneLine(tab!.Title);
        if (title.Length == 0) title = UrlHelper.ToDisplay(url);

        try { Clipboard.SetText(title + Environment.NewLine + url); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.CopyLink.CopyPageLink", ex); StatusText.Text = "コピーできませんでした"; return; }

        StatusText.Text = !clean ? "タイトルとアドレスをコピーしました"
            : removed > 0 ? "追跡用の情報を " + removed + " 個除いて、タイトルとアドレスをコピーしました"
            : "除く追跡用の情報はありませんでした（タイトルとアドレスをそのままコピーしました）";
    }

    /// <summary>改行・タブを空白1つにして、前後の空白を除く（タイトルに改行が入っていても、1行で扱うため）</summary>
    private static string OneLine(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        bool space = false;
        foreach (var c in s)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private void CopyTitleUrl_Click(object s, RoutedEventArgs e) => CopyPageLink(_current, false);
    private void CopyCleanTitleUrl_Click(object s, RoutedEventArgs e) => CopyPageLink(_current, true);
}
