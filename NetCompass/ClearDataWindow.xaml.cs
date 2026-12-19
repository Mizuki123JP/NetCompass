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

        try
        {
            if (_core != null && kinds != 0)
                await _core.Profile.ClearBrowsingDataAsync(kinds);
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "削除に失敗しました。\n" + ex.Message, "閲覧データの削除");
            return;
        }

        // 履歴は、ほかの削除が成功したあとに消す（失敗したときに、履歴だけ消えた状態にならないように）
        if (HistChk.IsChecked == true) { App.History.Clear(); MainWindow.ClearSavedBackHistoryAll(); }   // 休止前に控えた履歴も一緒に消す

        RetroMessage.Show(this, "選択した項目を削除しました。", "閲覧データの削除");
        Close();
    }, "ClearDataWindow.Delete_Click");
}
