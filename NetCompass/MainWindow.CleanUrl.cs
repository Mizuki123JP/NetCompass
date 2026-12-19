using System.Windows;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 追跡パラメータを除いてURLをコピー ─────────

    /// <summary>URLから追跡用の情報を除いて、クリップボードにコピーする（クリップボードに入れるだけで、通信はしない）</summary>
    private void CopyCleanUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) { StatusText.Text = "コピーできるアドレスがありません"; return; }
        var (clean, removed) = UrlCleaner.Clean(url);
        try { Clipboard.SetText(clean); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.CleanUrl.CopyCleanUrl", ex); StatusText.Text = "アドレスをコピーできませんでした"; return; }
        StatusText.Text = removed > 0
            ? "追跡用の情報を " + removed + " 個除いて、アドレスをコピーしました"
            : "除く追跡用の情報はありませんでした（アドレスをそのままコピーしました）";
    }

    /// <summary>タブのアドレス（休止中・読み込み前のタブも含む）</summary>
    private static string? TabAddress(BrowserTab tab)
    {
        var src = tab.WebView.CoreWebView2?.PageUrl();
        if (!string.IsNullOrEmpty(src) && !src.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return src;
        return tab.PendingUrl ?? tab.SavedStateUrl ?? src;
    }

    private void CopyCleanUrl_Click(object s, RoutedEventArgs e)
    {
        if (_current != null) CopyCleanUrl(TabAddress(_current));
    }

    /// <summary>アドレスバーの右クリック用：表示中のアドレスが開いているページのものなら、そのページの本当のアドレスを、入力中の別のアドレスなら、入力した文字を使う</summary>
    private string? AddressBarUrl()
    {
        var typed = AddressBox.Text.Trim();
        var tabUrl = _current != null ? TabAddress(_current) : null;
        if (typed.Length == 0 || (tabUrl != null && UrlHelper.ToDisplay(tabUrl) == typed)) return tabUrl;
        return typed;
    }

    /// <summary>クリップボードの1行目（空行は飛ばす）をアドレス欄に入れて開く。URLでなければ検索になる</summary>
    private void AddressPasteGo_Click(object s, RoutedEventArgs e)
    {
        if (ClipboardFirstLine() is not { } line) return;
        CloseAddressSuggest();
        SetAddressText(line);
        NavigateTo(line);
        _current?.WebView.Focus();
    }

    /// <summary>タブバーの空き部分から：いまのページは残して、新しいタブで開く</summary>
    private void TabBarPasteGo_Click(object s, RoutedEventArgs e)
    {
        if (ClipboardFirstLine() is not { } line) return;
        if (KeywordSearch.TryMatch(line, App.Settings.Data.SearchKeywords) is { } kw) line = kw.Url;
        var url = UrlHelper.Normalize(line, App.Settings.SearchTemplate);
        if (url.Length > 0) _ = AddTabAsync(url);
    }

    private string? ClipboardFirstLine()
    {
        string text = "";
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.AddressPasteGo_Click", ex); }
        var line = text.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0);
        if (line == null) StatusText.Text = "クリップボードに文字がありません";
        return line;
    }

    private void AddressCopyCleanUrl_Click(object s, RoutedEventArgs e) => CopyCleanUrl(AddressBarUrl());

    private void AddressShowQr_Click(object s, RoutedEventArgs e) => ShowQrFor(AddressBarUrl());

    private void TabCopyCleanUrl_Click(object s, RoutedEventArgs e)
    {
        if (TabFromMenu(s) is { } tab) CopyCleanUrl(TabAddress(tab));
    }
}
