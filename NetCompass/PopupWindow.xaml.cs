using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NetCompass;

/// <summary>
/// window.open() で開かれた「ポップアップ型」のウィンドウ（Googleログイン、Apple/Microsoftログイン、3Dセキュア認証など）。
/// 開いたページ（opener）と本物のウィンドウとしてつながっているので、
/// window.opener への postMessage や、完了時の window.close() が正しく動く。
/// </summary>
public partial class PopupWindow : Window
{
    private readonly MainWindow _main;
    private readonly WebView2 _web = new();
    private BrowserTab? _dlTab;          // このポップアップで始まったダウンロードの持ち主（ダウンロード画面の行と結びつける）
    private bool _forceClose;

    public PopupWindow(MainWindow main, Window? owner = null)
    {
        InitializeComponent();
        _main = main;
        Owner = owner ?? main;
        Host.Children.Add(_web);
        // ダウンロード中に閉じられたら、終わるまで隠して残す（WebView2 を破棄すると、進捗の通知が途切れるため）
        Closing += (_, ev) =>
        {
            if (_forceClose || _dlTab == null || !HasActiveDownload()) return;
            ev.Cancel = true;
            Hide();
            MainWindow.SilenceHiddenCore(_web.CoreWebView2);   // 隠して残している間、音や動画が鳴り続けないようにする
            _ = CloseWhenDownloadDoneAsync();
        };
        Closed += (_, _) =>
        {
            try { _web.Dispose(); } catch (Exception ignoredEx1) { Program.LogIgnored("PopupWindow.PopupWindow", ignoredEx1); }
            MainWindow.CloseHiddenHostIfIdle();
        };
    }

    /// <summary>開く側のイベントに、このウィンドウの WebView2 を渡す（deferral の完了は呼び出し側）</summary>
    public async Task AttachAsync(CoreWebView2NewWindowRequestedEventArgs e, string userAgent)
    {
        ApplySize(e.WindowFeatures);
        Show();                                   // WebView2 は表示されてから初期化する

        // 開く側と同じプロファイル（Stealth なら InPrivate）で作る。違うと、開いた側とつなげられない
        await MainWindow.EnsureCoreAsync(_web, _main.IsStealth);
        var core = _web.CoreWebView2;
        PdfViewerHost.Attach(core, () => { var dlg = new PrintWindow(core) { Owner = this }; dlg.ShowDialog(); }, () => _web.ZoomFactor);
        WebViewUi.AttachDialogs(_web);
        WebViewUi.AttachBasicMenu(this, core);
        core.PermissionRequested += (_, ev) => _main.OnPermissionRequested(ev, this);
        core.Settings.UserAgent = userAgent;
        SmoothScroll.Attach(core);
        ClientHints.Apply(core, userAgent);
        ForceFont.Apply(core);
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;   // 通常のタブと同じく、Edge 標準の保存は使わない
        core.Settings.IsGeneralAutofillEnabled = false;
        core.ServerCertificateErrorDetected += (_, ev) => ErrorPage.HandleCertError(ev, _main.IsStealth);
        core.LaunchingExternalUriScheme += (_, ev) => { if (App.Settings.Data.BlockExternalApps) ev.Cancel = true; };

        // ポップアップの中で始まったダウンロードも、NetCompass のダウンロード画面で管理する
        // （受け持たないと、標準の Edge と同じダウンロード表示が出てしまう）
        _dlTab = new BrowserTab(_web) { IsStealth = _main.IsStealth };
        core.DownloadStarting += (_, ev) => _main.OnDownloadStarting(_dlTab!, core, ev, this);

        core.WindowCloseRequested += (_, _) => Dispatcher.BeginInvoke(new Action(Close));
        core.DocumentTitleChanged += (_, _) =>
            Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "NetCompass" : core.DocumentTitle;
        core.SourceChanged += (_, _) => UpdateHost(core.PageUrl());
        core.NewWindowRequested += (_, ev) =>
        {
            // ポップアップの中からさらに開かれたものは、メインのタブで開く
            ev.Handled = true;
            if (MainWindow.IsPopupBlocked(core.PageUrl(), ev)) return;
            if (!string.IsNullOrEmpty(ev.Uri) && ev.Uri != "about:blank")
            {
                if (_main.IsHiddenHost) NetCompass.App.OpenExternal(new List<string> { ev.Uri });
                else _main.OpenInNewTab(ev.Uri);
            }
        };

        e.NewWindow = core;
        e.Handled = true;
        UpdateHost(core.PageUrl());
    }

    private bool HasActiveDownload() => _dlTab != null && MainWindow.HasActiveDownload(_dlTab);

    /// <summary>持ち主のウィンドウが閉じても、残す必要があるか</summary>
    internal bool HasDownloadToKeep => _dlTab != null && MainWindow.NeedsKeeping(_dlTab);

    private async Task CloseWhenDownloadDoneAsync()
    {
        try
        {
            var limit = DateTime.UtcNow.AddHours(12);   // 止まったままのダウンロードで、いつまでも残さない
            while (HasActiveDownload() && DateTime.UtcNow < limit)
                await Task.Delay(1000);
        }
        catch (Exception ignoredEx2) { Program.LogIgnored("PopupWindow.CloseWhenDownloadDoneAsync", ignoredEx2); }
        _forceClose = true;
        try { Close(); } catch (Exception ignoredEx3) { Program.LogIgnored("PopupWindow.CloseWhenDownloadDoneAsync", ignoredEx3); }
    }

    private void ApplySize(CoreWebView2WindowFeatures f)
    {
        var area = SystemParameters.WorkArea;
        double w = f.HasSize ? f.Width + 16 : Width;
        double h = f.HasSize ? f.Height + 70 : Height;      // タイトルバー＋アドレス帯の分を足す
        Width = Math.Clamp(w, MinWidth, area.Width);
        Height = Math.Clamp(h, MinHeight, area.Height);

        if (f.HasPosition)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(f.Left, area.Left, Math.Max(area.Left, area.Right - Width));
            Top = Math.Clamp(f.Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
    }

    private void UpdateHost(string? source)
    {
        if (string.IsNullOrEmpty(source) || source == "about:blank")
        {
            HostText.Text = "読み込み中...";
            LockImg.Visibility = Visibility.Collapsed;
            return;
        }
        bool bypassed = ErrorPage.IsCertBypassed(source, _main.IsStealth);
        CertMark.Show(HostText, source, bypassed);
        bool https = source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (https && TryFindResource(bypassed ? "IconUnlock" : "IconLock") is System.Windows.Media.ImageSource img)
        {
            LockImg.Source = img;
            LockImg.Visibility = Visibility.Visible;
        }
        else LockImg.Visibility = Visibility.Collapsed;
    }
}
