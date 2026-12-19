using System.Text;
using System.Windows;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 開いているタブの一覧をコピー ─────────
    // 「編集」→「すべてのタブをコピー」と、タブグループの見出しの右クリックから使う。
    // 形式は3つ：Markdown のリスト／タイトルとURL（タイトルとアドレスを2行ずつ、空行で区切る）／URLだけ。
    // 「追跡パラメータを除く」をオンにすると、アドレスから utm_* や fbclid などを取り除く（設定に覚えておく）。
    // クリップボードに入れるだけで、通信はしない。アドレスが無いタブ（ポータル・空白・エラー表示など）は入れない

    private enum TabListFormat { Markdown, TitleAndUrl, UrlOnly }

    private void CopyTabsMarkdown_Click(object s, RoutedEventArgs e) => CopyTabList(_tabs.ToList(), TabListFormat.Markdown, "すべてのタブ");
    private void CopyTabsText_Click(object s, RoutedEventArgs e) => CopyTabList(_tabs.ToList(), TabListFormat.TitleAndUrl, "すべてのタブ");
    private void CopyTabsUrls_Click(object s, RoutedEventArgs e) => CopyTabList(_tabs.ToList(), TabListFormat.UrlOnly, "すべてのタブ");

    /// <summary>「追跡パラメータを除く」のオン／オフ（設定に保存し、開いているすべてのウィンドウのチェックをそろえる）</summary>
    private void CopyTabsClean_Click(object s, RoutedEventArgs e)
    {
        bool on = ((System.Windows.Controls.MenuItem)s).IsChecked;
        App.Settings.Data.CopyTabsClean = on;
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>())
            w.CopyTabsCleanMenu.IsChecked = on;
    }

    private void CopyTabList(IReadOnlyList<BrowserTab> tabs, TabListFormat format, string scope)
    {
        bool clean = App.Settings.Data.CopyTabsClean;
        var sb = new StringBuilder();
        int count = 0, skipped = 0, removedTotal = 0;
        foreach (var tab in tabs)
        {
            var url = TabAddress(tab);
            if (string.IsNullOrWhiteSpace(url) || PortalPage.IsPortal(url)
                || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }
            if (clean) { var (c, r) = UrlCleaner.Clean(url); url = c; removedTotal += r; }

            var title = OneLine(tab.Title);
            if (title.Length == 0) title = UrlHelper.ToDisplay(url);

            switch (format)
            {
                case TabListFormat.Markdown:
                    sb.Append("- [").Append(EscapeMarkdownTitle(title)).Append("](").Append(EscapeMarkdownUrl(url)).Append(')').AppendLine();
                    break;
                case TabListFormat.TitleAndUrl:
                    if (count > 0) sb.AppendLine();   // タブとタブのあいだは、空行
                    sb.AppendLine(title).AppendLine(url);
                    break;
                default:
                    sb.AppendLine(url);
                    break;
            }
            count++;
        }

        if (count == 0) { StatusText.Text = scope + "に、コピーできるアドレスがありません"; return; }
        try { Clipboard.SetText(sb.ToString()); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.CopyTabs.CopyTabList", ex); StatusText.Text = "コピーできませんでした"; return; }

        var msg = scope + "の " + count + " 件を、コピーしました";
        if (clean) msg += removedTotal > 0 ? "（追跡用の情報を " + removedTotal + " 個除きました）" : "（除く追跡用の情報はありませんでした）";
        if (skipped > 0) msg += "。アドレスの無い " + skipped + " 件は入れていません";
        StatusText.Text = msg;
    }

    /// <summary>Markdown のリンクの文字に入れると壊れる記号（\ [ ]）に、バックスラッシュを付ける</summary>
    private static string EscapeMarkdownTitle(string s)
        => s.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");

    /// <summary>Markdown のリンクのアドレスに入れると壊れる文字（空白と括弧）を、%エンコードにする</summary>
    private static string EscapeMarkdownUrl(string s)
        => s.Replace(" ", "%20").Replace("(", "%28").Replace(")", "%29");
}
