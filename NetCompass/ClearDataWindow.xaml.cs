using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class ClearDataWindow : Window
{
    private readonly CoreWebView2? _core;

    public ClearDataWindow(CoreWebView2? core)
    {
        _core = core;
        InitializeComponent();
    }

    private void Delete_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var kinds = (CoreWebView2BrowsingDataKinds)0;
        if (CacheChk.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.DiskCache;
        if (CookieChk.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.Cookies;
        if (EdgeFormChk.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill;
        if (EdgePassChk.IsChecked == true) kinds |= CoreWebView2BrowsingDataKinds.PasswordAutosave;

        bool deferred = false;
        try
        {
            if (kinds != 0)
            {
                if ((kinds & CoreWebView2BrowsingDataKinds.Cookies) != 0) LoginDiag.Note("「閲覧データの削除」で、Cookie の削除が実行されました");
                // Stealth ウィンドウから開いたときは、そのプロファイルと、ディスクに残っている通常のプロファイルの両方を消す
                if (_core != null && _core.Profile.IsInPrivateModeEnabled)
                    await _core.Profile.ClearBrowsingDataAsync(kinds);
                if (MainWindow.NormalProfileCore() is { } normal)
                    await normal.Profile.ClearBrowsingDataAsync(kinds);
                else { WebViewCleanup.Defer(kinds); deferred = true; }
            }
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "削除に失敗しました。\n" + ex.Message, "閲覧データの削除");
            return;
        }

        // 履歴は、ほかの削除が成功したあとに消す（失敗したときに、履歴だけ消えた状態にならないように）
        if (HistChk.IsChecked == true) { App.History.Clear(); MainWindow.ClearSavedBackHistoryAll(); }   // 休止前に控えた履歴も一緒に消す

        RetroMessage.Show(this, deferred
            ? "選択した項目の削除を受け付けました。通常のウィンドウ側のデータは、次に通常のウィンドウを開いたときに削除します。"
            : "選択した項目を削除しました。", "閲覧データの削除");
        Close();
    }, "ClearDataWindow.Delete_Click");
}
