namespace NetCompass;

public partial class MainWindow
{
    internal static readonly ToolbarItem[] ToolbarItemList =
    {
        new("back", "戻る"),
        new("forward", "進む"),
        new("history", "移動履歴（▼）"),
        new("reload", "更新／中止"),
        new("home", "ホーム"),
        new("address", "アドレスバー"),
        new("search", "検索バー"),
        new("downloads", "ダウンロード"),
        new("print", "印刷"),
        new("newtab", "新しいタブ", "\uE710", (w, s, e) => w.NewTab_Click(s!, e)),
        new("reopen", "閉じたタブを開き直す", "\uE7A7", (w, s, e) => w.ReopenTab_Click(s!, e)),
        new("favorites", "お気に入りの整理", "\uE728", (w, s, e) => w.ManageFavorites_Click(s!, e)),
        new("historylist", "履歴を表示", "\uE81C", (w, s, e) => w.ShowHistory_Click(s!, e)),
        new("find", "ページ内を検索", "\uE721", (w, s, e) => w.Find_Click(s!, e)),
        new("zoomout", "縮小", "\uE71F", (w, s, e) => w.ZoomOut_Click(s!, e)),
        new("zoomin", "拡大", "\uE8A3", (w, s, e) => w.ZoomIn_Click(s!, e)),
        new("screenshot", "ページ全体を撮影", "\uE722", (w, s, e) => w.Screenshot_Click(s!, e)),
        new("fullscreen", "全画面表示", "\uE740", (w, s, e) => w.FullScreen_Click(s!, e)),
        new("qr", "QRコード", "\uED14", (w, s, e) => w.ShowQr_Click(s!, e)),
        new("media", "メディア一覧", "\uE8B9", (w, s, e) => w.Media_Click(s!, e)),
        new("settings", "環境設定", "\uE713", (w, s, e) => w.Settings_Click(s!, e)),
        new("translate", "ページを翻訳／元に戻す", "\uF2B7", (w, s, e) => w.TranslateButton_Click(s!, e)),
        new("newwindow", "新しいウィンドウ", "\uE78B", (w, s, e) => w.NewWindow_Click(s!, e)),
        new("stealth", "新しい Stealth ウィンドウ", "\uE727", (w, s, e) => w.NewStealth_Click(s!, e)),
        new("closetab", "タブを閉じる", "\uE711", (w, s, e) => w.CloseTab_Click(s!, e)),
        new("openfile", "ファイルを開く", "\uE8E5", (w, s, e) => w.OpenFile_Click(s!, e)),
        new("save", "名前を付けて保存", "\uE74E", (w, s, e) => w.SaveHtml_Click(s!, e)),
        new("pdf", "PDFとして保存", "\uEA90", (w, s, e) => w.SavePdf_Click(s!, e)),
        new("mail", "ページをメールで送信", "\uE715", (w, s, e) => w.SendMail_Click(s!, e)),
        new("props", "プロパティ", "\uE946", (w, s, e) => w.PageProps_Click(s!, e)),
        new("copyurl", "追跡パラメータを除いてURLをコピー", "\uE71B", (w, s, e) => w.CopyCleanUrl_Click(s!, e)),
        new("copytitle", "タイトルとURLをコピー", "\uF413", (w, s, e) => w.CopyTitleUrl_Click(s!, e)),
        new("top", "ページの先頭へ", "\uE74A", (w, s, e) => w.ScrollToTop_Click(s!, e)),
        new("bottom", "ページの末尾へ", "\uE74B", (w, s, e) => w.ScrollToBottom_Click(s!, e)),
        new("zoomreset", "拡大率を100%に", "\uE9A6", (w, s, e) => w.ZoomReset_Click(s!, e)),
        new("reader", "リーダーモード", "\uE736", (w, s, e) => w.Reader_Click(s!, e)),
        new("source", "ページのソース", "\uE943", (w, s, e) => w.ViewSource_Click(s!, e)),
        new("splitright", "左右に分割表示", "\uE90D", (w, s, e) => w.SplitMenuRight_Click(s!, e)),
        new("splitbottom", "上下に分割表示", "\uE90E", (w, s, e) => w.SplitMenuBottom_Click(s!, e)),
        new("splitclose", "分割表示を解除", "\uE8BB", (w, s, e) => w.SplitClose_Click(s!, e)),
        new("addfav", "お気に入りに追加", "\uE734", (w, s, e) => w.AddFavorite_Click(s!, e)),
        new("readlater", "あとで読む", "\uE823", (w, s, e) => w.ReadLaterAdd_Click(s!, e)),
        new("readlist", "あとで読むリスト", "\uE8FD", (w, s, e) => w.ReadingList_Click(s!, e)),
        new("anchoradd", "アンカーを追加", "\uE840", (w, s, e) => w.AnchorAdd_Click(s!, e)),
        new("anchorlist", "アンカー一覧", "\uE81D", (w, s, e) => w.AnchorList_Click(s!, e)),
        new("password", "パスワードマネージャー", "\uE8D7", (w, s, e) => w.PasswordManager_Click(s!, e)),
        new("cleardata", "閲覧データの削除", "\uE74D", (w, s, e) => w.ClearData_Click(s!, e)),
        new("command", "クイックコマンド", "\uE756", (w, s, e) => w.QuickCommand_Click(s!, e)),
        new("devtools", "開発者ツール", "\uEC7A", (w, s, e) => w.DevTools_Click(s!, e)),
        new("taskmgr", "タスクマネージャー", "\uE9D9", (w, s, e) => w.TaskManager_Click(s!, e)),
        new("miniview", "MiniViewで再生", "\uE8A7", (w, s, e) => w.MiniViewVideo_Click(s!, e)),
        new("links", "ページ内のリンク一覧", "\uE8F1", (w, s, e) => w.LinkList_Click(s!, e)),
        new("hide", "要素を選んで非表示", "\uECE4", (w, s, e) => w.HideElement_Click(s!, e)),
        new("watch", "ページをウォッチ", "\uE890", (w, s, e) => w.WatchPage_Click(s!, e)),
        new("watchlist", "ウォッチの一覧", "\uE9D5", (w, s, e) => w.WatchList_Click(s!, e)),
        new("memoadd", "メモを追加", "\uE70B", (w, s, e) => w.MemoAdd_Click(s!, e)),
        new("memolist", "メモの一覧", "\uE70F", (w, s, e) => w.MemoList_Click(s!, e)),
        new("highlight", "選択文字をハイライト", "\uE7E6", (w, s, e) => w.HighlightSelection_Click(s!, e)),
        new("scrapbook", "スクラップブック", "\uE82D", (w, s, e) => w.Scrapbook_Click(s!, e)),
        new("sitesettings", "サイトごとの権限・設定", "\uE9E9", (w, s, e) => w.SiteSettings_Click(s!, e)),
        new("translatesel", "選択範囲を翻訳", "\uE8C1", (w, s, e) => w.TranslateSelectionButton_Click(s!, e)),
        new("translatecfg", "翻訳の設定", "\uE90F", (w, s, e) => w.TranslateSettingsButton_Click(s!, e)),
        new("printpreview", "印刷プレビュー", "\uE8FF", (w, s, e) => w.PrintPreview_Click(s!, e)),
        new("sethome", "このページをホームに設定", "\uE80F", (w, s, e) => w.SetHomeToCurrent_Click(s!, e)),
        new("selectall", "すべて選択", "\uE8B3", (w, s, e) => w.SelectAll_Click(s!, e)),
        new("copy", "コピー", "\uE8C8", (w, s, e) => w.Copy_Click(s!, e)),
        new("cut", "切り取り", "\uE8C6", (w, s, e) => w.Cut_Click(s!, e)),
        new("copytitleonly", "タイトルをコピー", "\uE8AC", (w, s, e) => w.CopyTitleOnly_Click(s!, e)),
        new("copycleantitle", "タイトルと追跡なしURLをコピー", "\uF0E3", (w, s, e) => w.CopyCleanTitleUrl_Click(s!, e)),
        new("copytabs", "全タブのタイトルとURLをコピー", "\uE7C4", (w, s, e) => w.CopyTabsText_Click(s!, e)),
        new("addfavto", "フォルダーを指定してお気に入り追加", "\uE8F4", (w, s, e) => w.AddFavoriteTo_Click(s!, e)),
        new("addalltabs", "全タブをお気に入りに追加", "\uE8A4", (w, s, e) => w.AddAllTabsToFavorites_Click(s!, e)),
        new("readarchive", "既読アーカイブ", "\uE7B8", (w, s, e) => w.ReadingArchive_Click(s!, e)),
        new("webapp", "アプリとしてインストール", "\uE896", (w, s, e) => w.WebAppInstall_Click(s!, e)),
        new("duptabs", "重複タブを整理", "\uEA3C", (w, s, e) => w.DuplicateTabs_Click(s!, e)),
        new("export", "データのエクスポート", "\uEDE1", (w, s, e) => w.DataExport_Click(s!, e)),
        new("import", "データのインポート", "\uE8B5", (w, s, e) => w.DataImport_Click(s!, e)),
        new("hidereset", "非表示設定を解除", "\uE7B3", (w, s, e) => w.HideReset_Click(s!, e)),
        new("watchpick", "ページの一部をウォッチ", "\uE7C9", (w, s, e) => w.WatchPick_Click(s!, e)),
        new("watchlog", "ウォッチの通知履歴", "\uEA8F", (w, s, e) => w.WatchNotifyLog_Click(s!, e)),
        new("memoclear", "このページのメモを削除", "\uE74D", (w, s, e) => w.MemoClear_Click(s!, e)),
        new("hlclear", "ハイライトを削除", "\uE75C", (w, s, e) => w.HighlightClear_Click(s!, e)),
        new("news", "お知らせ", "\uE789", (w, s, e) => w.Announcements_Click(s!, e)),
        new("shortcuts", "ショートカット一覧", "\uE765", (w, s, e) => w.Shortcuts_Click(s!, e)),
        new("keys", "キー割り当て", "\uE92E", (w, s, e) => w.KeyBindings_Click(s!, e)),
        new("update", "更新の確認", "\uE895", (w, s, e) => w.CheckUpdate_Click(s!, e)),
        new("about", "バージョン情報", "\uE897", (w, s, e) => w.About_Click(s!, e)),
        new("exit", "終了", "\uE7E8", (w, s, e) => w.Exit_Click(s!, e)),
    };

    private void TranslateButton_Click(object s, System.Windows.RoutedEventArgs e)
    {
        if (_current is not { } tab || tab.WebView.CoreWebView2 is not { } core) return;
        if (tab.PageTranslated) { tab.PageTranslated = false; tab.TranslateContinues = false; RestorePageTranslation(core); return; }
        var block = TranslationGuard.BlockReason(IsStealth || tab.IsStealth, core.PageUrl());
        if (block != null || tab.ReaderOn) { StatusText.Text = block ?? "リーダーモード中は翻訳できません"; return; }
        StartTranslatePage(tab, core);
    }

    private void TranslateSelectionButton_Click(object s, System.Windows.RoutedEventArgs e)
    {
        if (_current is { } tab && tab.WebView.CoreWebView2 is { } core) StartTranslateSelection(tab, core, this);
    }

    private void TranslateSettingsButton_Click(object s, System.Windows.RoutedEventArgs e) => Settings_Click(s, e);
}
