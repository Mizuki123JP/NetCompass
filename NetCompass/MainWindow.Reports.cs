using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

public partial class MainWindow
{
    private const string ReportExplain =
        "不具合の調査のために、エラーの記録（crash.log・ignored.log・miniview.log）と、NetCompass・Windows のバージョンを、"
        + "お知らせサーバーに匿名で送ります（起動後と、その後30分ごと。すでにある記録も含みます）。\n\n"
        + "URL・ユーザー名・PC名・メールアドレス・IPアドレスは、送る前にできる限り伏せ字にしますが、完全ではありません。"
        + "パスワード関係の記録は送りません。\n\n「ヘルプ」メニューから、いつでも変更できます。";

    /// <summary>初回だけ、送ってよいかを聞く</summary>
    private void AskReportConsent()
    {
        var d = App.Settings.Data;
        if (IsStealth || d.ReportsAsked) return;
        d.ReportsAsked = true;
        SetReports(ConfirmReports());
    }

    /// <summary>送信してよいかを聞く（MetroUI では NetCompass の画面を使う。初期の選択は「いいえ」）</summary>
    private bool ConfirmReports()
    {
        var message = ReportExplain + "\n\n送信を許可しますか？";
        return ThemeManager.IsMetro
            ? RetroMessage.Show(this, message, "匿名レポートの送信", confirm: true, defaultNo: true)
            : MessageBox.Show(this, message, "匿名レポートの送信",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void SetReports(bool on)
    {
        App.Settings.Data.ReportsEnabled = on;
        App.Settings.Data.ReportsAsked = true;
        App.Settings.Save();
        if (on) _ = Task.Run(ReportService.SendAsync);
    }

    private void Reports_Click(object s, RoutedEventArgs e)
    {
        if (App.Settings.Data.ReportsEnabled) { SetReports(false); StatusText.Text = "匿名レポートの送信を停止しました"; return; }
        if (!ConfirmReports()) return;
        SetReports(true);
        StatusText.Text = "匿名レポートの送信を許可しました";
    }

    private void HelpReports_Loaded(object s, RoutedEventArgs e)
    {
        if (s is not MenuItem item) return;
        item.IsChecked = App.Settings.Data.ReportsEnabled;
        if (item.Parent is MenuItem parent)
            parent.SubmenuOpened += (_, _) => item.IsChecked = App.Settings.Data.ReportsEnabled;
    }

    // ───────── ウィンドウが狭いときのツールバー ─────────

    /// <summary>アドレスバーの幅を残すように、検索バーを縮める（狭すぎるときは隠す）</summary>
    private void ToolBar_SizeChanged(object s, SizeChangedEventArgs e)
    {
        double rest = ToolBarBorder.ActualWidth - NavPanel.ActualWidth - ToolRightPanel.ActualWidth - 32;
        double search = Math.Min(Math.Clamp(rest * 0.3, 80, 220), rest - 200);
        SearchBorder.Visibility = search < 60 || !ToolbarCatalog.Current().Contains("search") ? Visibility.Collapsed : Visibility.Visible;
        if (search >= 60) SearchBorder.Width = Math.Floor(search);
    }

    private void FocusSearch()
    {
        var box = SearchBorder.Visibility == Visibility.Visible ? SearchBox : AddressBox;
        box.Focus();
        box.SelectAll();
    }
}
