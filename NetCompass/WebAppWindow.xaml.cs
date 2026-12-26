using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NetCompass;

/// <summary>
/// インストールしたサイトのアプリ（PWA）を開く、専用のウィンドウ。
///  ・タブとアドレスバーは無く、戻る・進む・再読み込み・最初のページ・ブラウザーで開く だけを置く
///  ・通常のタブと同じプロファイルを使う（ログインの状態はブラウザーと共通）
///  ・アプリの範囲（scope）の外へ移動したときは、アドレスを帯に出す（ログインの往復などで外へ出ることがあるので、止めはしない）
///  ・リンクから新しいウィンドウで開かれるページは、NetCompass のタブで開く（ログインなどの小窓は、そのまま小窓で開く）
///  ・タスクバーでは NetCompass 本体と別のアプリとして並び、ピン留めするとこのアプリとして起動し直せる
///  ・閉じたときの位置と大きさは、アプリごとに覚える
/// </summary>
public partial class WebAppWindow : Window
{
    public WebAppEntry Entry { get; }
    private readonly WebView2 _web = new();

    private WebAppWindow(WebAppEntry app)
    {
        InitializeComponent();
        Entry = app;
        Title = app.Name;
        var icon = WebAppInstaller.LoadSavedIcon(app.Id);
        if (icon != null) Icon = icon;
        // 以前に作ったアプリのアイコンを直してから、ウィンドウにも反映する
        AsyncHandler.Run(async () =>
        {
            await WebAppInstaller.RepairAsync(app);
            if (WebAppInstaller.LoadSavedIcon(app.Id) is { } fixedIcon) Icon = fixedIcon;
        }, "WebAppWindow.RepairIcon");
        ApplyTheme(app.ThemeColor);
        ApplySavedBounds(app);
        Host.Children.Add(_web);
        SourceInitialized += (_, _) =>
        {
            try
            {
                var exe = Environment.ProcessPath ?? "";
                WinProps.ApplyToWindow(new WindowInteropHelper(this).Handle, WebAppInstaller.AppUserModelId(app.Id),
                    $"\"{exe}\" {WebAppStore.ArgPrefix}{app.Id}", app.Name, WebAppStore.IconPath(app.Id));
            }
            catch (Exception ex) { Program.LogIgnored("WebAppWindow.SourceInitialized", ex); }   // 付けられなくても、NetCompass の仲間として並ぶだけ
        };
        PreviewKeyDown += OnKey;
        Closing += (_, e) =>
        {
            // ダウンロード中に閉じられたら、終わるまで隠して残す（WebView2 を破棄すると途切れるため）
            if (!_forceClose && _tab != null && HasActiveDownload())
            {
                e.Cancel = true;
                MainWindow.SilenceHiddenCore(_web.CoreWebView2);
                Hide();
                AsyncHandler.Run(CloseAfterDownloadAsync, "WebAppWindow.CloseAfterDownload");
                return;
            }
            if (_mini is { } mini) { _mini = null; mini.Close(); }   // アンインストールなど
            var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            WebAppStore.SaveBounds(Entry.Id, b.Left, b.Top, b.Width, b.Height, WindowState == WindowState.Maximized);
        };
        Closed += (_, _) => { try { if (!_webGone) _web.Dispose(); } catch (Exception ex) { Program.LogIgnored("WebAppWindow.Closed", ex); } };
        Loaded += (_, _) => AsyncHandler.Run(InitAsync, "WebAppWindow.Init");
    }

    /// <summary>
    /// アプリを開く。同じアプリのウィンドウがすでに開いていれば、それを前に出す。
    /// アプリが見つからない（アンインストール済み）ときは false
    /// </summary>
    public static bool Open(string id)
    {
        var existing = System.Windows.Application.Current.Windows.OfType<WebAppWindow>().FirstOrDefault(w => w.Entry.Id == id);
        if (existing != null)
        {
            if (!existing.IsVisible && existing._mini == null) existing.Show();   // ダウンロード待ちで隠れているとき
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            if (existing._mini is { } mini)   // MiniView に出している間は、そちらを前に出す
            {
                if (mini.WindowState == WindowState.Minimized) mini.WindowState = WindowState.Normal;
                mini.Activate();
                return true;
            }
            existing.Activate();
            return true;
        }
        var app = WebAppStore.Find(id);
        if (app == null) return false;
        var w = new WebAppWindow(app);
        w.Show();
        w.Activate();
        return true;
    }

    private void ApplyTheme(string color)
    {
        var hex = WebAppInstaller.NormalizeColor(color);
        if (hex.Length == 0) return;
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            ThemeStrip.Background = brush;
            ThemeStrip.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { Program.LogIgnored("WebAppWindow.ApplyTheme", ex); }
    }

    private void ApplySavedBounds(WebAppEntry app)
    {
        if (app.Width < MinWidth || app.Height < MinHeight) { WindowStartupLocation = WindowStartupLocation.CenterScreen; return; }
        // 画面の構成が変わって、見えない位置に出ないようにする
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
        Width = Math.Min(app.Width, vw);
        Height = Math.Min(app.Height, vh);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Math.Clamp(app.Left, vl, Math.Max(vl, vl + vw - Width));
        Top = Math.Clamp(app.Top, vt, Math.Max(vt, vt + vh - Height));
        if (app.Maximized) WindowState = WindowState.Maximized;
    }

    private async Task InitAsync()
    {
        await MainWindow.EnsureCoreAsync(_web, false);
        var core = _web.CoreWebView2;
        PdfViewerHost.Attach(core, () => { var dlg = new PrintWindow(core) { Owner = this }; dlg.ShowDialog(); if (dlg.WantPdf) { /* PWA 印刷プレビュー内から保存可能 */ } }, () => _web.ZoomFactor);
        var tab = _tab = new BrowserTab(_web) { DefaultUserAgent = core.Settings.UserAgent, AppHost = this };
        core.ContextMenuRequested += (_, e) => ShowMenu(core, e);
        WebViewUi.AttachDialogs(_web);
        core.PermissionRequested += (_, e) =>
        {
            MainWindow.ServiceHost().OnPermissionRequested(e, _mini != null ? _mini : this);
            MainWindow.CloseHiddenHostIfIdle();   // 確認の画面のあとで実行される
        };
        core.DownloadStarting += (_, e) =>
        {
            MainWindow.ServiceHost().OnDownloadStarting(tab, core, e, _mini != null ? _mini : this);
            MainWindow.CloseHiddenHostIfIdle();
        };
        MainWindow.ApplyUserAgent(tab);
        core.Settings.IsStatusBarEnabled = true;

        core.DocumentTitleChanged += (_, _) =>
        {
            var t = core.DocumentTitle;
            // ページのタイトルがアプリ名と同じなら、重ねて出さない
            Title = string.IsNullOrWhiteSpace(t) || t == Entry.Name ? Entry.Name : $"{Entry.Name} - {t}";
        };
        core.HistoryChanged += (_, _) =>
        {
            BackBtn.IsEnabled = core.CanGoBack;
            ForwardBtn.IsEnabled = core.CanGoForward;
        };
        core.SourceChanged += (_, _) => UpdateScope(core.PageUrl());
        core.NavigationStarting += (_, e) => MainWindow.ApplyUserAgent(tab, e.Uri);   // ログインのページでは標準のユーザーエージェントにする（通常のタブと同じ）
        core.ServerCertificateErrorDetected += (_, e) => ErrorPage.HandleCertError(e, false);
        core.LaunchingExternalUriScheme += (_, e) => { if (NetCompass.App.Settings.Data.BlockExternalApps) e.Cancel = true; };
        core.WindowCloseRequested += (_, _) => Dispatcher.BeginInvoke(new Action(Close));
        core.NewWindowRequested += (_, e) =>
        {
            if (MainWindow.IsPopupBlocked(core.PageUrl(), e)) { e.Handled = true; return; }
            // window.open() の小窓（大きさの指定あり・ログインなど）は、開いたページとつながったまま NetCompass の小窓で開く
            if (e.WindowFeatures.HasSize || string.IsNullOrEmpty(e.Uri) || e.Uri == "about:blank") { OpenPopup(e, core.Settings.UserAgent); return; }
            e.Handled = true;
            // それ以外（target="_blank" のリンクなど）は、NetCompass のタブで開く
            NetCompass.App.OpenExternal(new List<string> { e.Uri });
        };
        core.Navigate(Entry.StartUrl);
    }

    private bool _forceClose;

    private bool HasActiveDownload()
        => _tab?.StartingDownloads > 0 || NetCompass.App.Downloads.Any(d => d.InProgress && ReferenceEquals(d.StartedFrom, _tab));

    private async Task CloseAfterDownloadAsync()
    {
        var limit = DateTime.UtcNow.AddHours(12);
        while (HasActiveDownload() && DateTime.UtcNow < limit)
        {
            await Task.Delay(1000);
            if (IsVisible) return;   // 待っている間に開き直された
        }
        _forceClose = true;
        Close();
    }

    private void OpenPopup(CoreWebView2NewWindowRequestedEventArgs e, string userAgent)
    {
        var deferral = e.GetDeferral();
        e.Handled = true;
        Dispatcher.BeginInvoke(new Action(() => AsyncHandler.Run(async () =>
        {
            try { await new PopupWindow(MainWindow.ServiceHost(), _mini != null ? _mini : this).AttachAsync(e, userAgent); }
            finally { deferral.Complete(); }
        }, "WebAppWindow.OpenPopup")));
    }

    private void Print()
    {
        var core = _web.CoreWebView2;
        if (core == null) return;
        Window owner = _mini != null ? _mini : this;
        var dlg = new PrintWindow(core) { Owner = owner };
        dlg.ShowDialog();
        if (!dlg.WantPdf) return;
        var save = new Microsoft.Win32.SaveFileDialog { Filter = "PDF ファイル (*.pdf)|*.pdf", FileName = FileNames.Clean(Entry.Name) + ".pdf" };
        if (save.ShowDialog(owner) != true) return;
        AsyncHandler.Run(async () =>
        {
            try { await JsonFile.WriteAtomicAsync(save.FileName, tmp => core.PrintToPdfAsync(tmp)); }
            catch (Exception ex) { RetroMessage.Show(owner, "保存に失敗しました。\n" + ex.Message, "PDFとして保存"); }
        }, "WebAppWindow.SavePdf");
    }

    private void UpdateScope(string? url)
    {
        bool inScope = WebAppStore.InScope(Entry, url);
        bool bypassed = ErrorPage.IsCertBypassed(url, false);
        OutOfScope.Visibility = inScope && !bypassed ? Visibility.Collapsed : Visibility.Visible;
        ScopeLabel.Text = inScope ? "証明書エラーを無視中: " : "アプリの外のページ: ";
        if (!inScope || bypassed) CertMark.Show(HostText, url ?? "", bypassed);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var core = _web.CoreWebView2;
        if (core == null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (key == Key.F5 || (mods == ModifierKeys.Control && key == Key.R)) { core.Reload(); e.Handled = true; }
        else if (mods == ModifierKeys.Alt && key == Key.Left) { if (core.CanGoBack) core.GoBack(); e.Handled = true; }
        else if (mods == ModifierKeys.Alt && key == Key.Right) { if (core.CanGoForward) core.GoForward(); e.Handled = true; }
        else if (mods == ModifierKeys.Alt && key == Key.Home) { core.Navigate(Entry.StartUrl); e.Handled = true; }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Y) { OpenMini(true); e.Handled = true; }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.O) { OpenInBrowser(); e.Handled = true; }
        else if (mods == ModifierKeys.Control && key == Key.P) { e.Handled = true; Dispatcher.BeginInvoke(new Action(Print)); }
        else if (key == Key.F12 && NetCompass.App.Settings.Data.DevToolsEnabled) { core.OpenDevToolsWindow(); e.Handled = true; }
    }

    private void OpenInBrowser()
    {
        var url = _web.CoreWebView2?.PageUrl();
        if (!string.IsNullOrEmpty(url)) NetCompass.App.OpenExternal(new List<string> { url });
    }

    private void Back_Click(object s, RoutedEventArgs e) { if (_web.CoreWebView2?.CanGoBack == true) _web.CoreWebView2.GoBack(); }
    private void Forward_Click(object s, RoutedEventArgs e) { if (_web.CoreWebView2?.CanGoForward == true) _web.CoreWebView2.GoForward(); }
    private void Reload_Click(object s, RoutedEventArgs e) => _web.CoreWebView2?.Reload();
    private void Home_Click(object s, RoutedEventArgs e) => _web.CoreWebView2?.Navigate(Entry.StartUrl);
    private void OpenInBrowser_Click(object s, RoutedEventArgs e) => OpenInBrowser();
}
