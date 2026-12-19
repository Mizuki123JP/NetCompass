using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>
/// サイトのアプリ化（PWA）：「ツール」→「このサイトをアプリとしてインストール」と「インストールしたアプリ」。
/// 仕組みは WebAppInstaller.cs、アプリのウィンドウは WebAppWindow
/// </summary>
public partial class MainWindow
{
    private bool _webAppInstalling;

    private void WebAppInstall_Click(object s, RoutedEventArgs e)
        => AsyncHandler.Run(InstallCurrentAsWebAppAsync, "MainWindow.WebAppInstall");

    private async Task InstallCurrentAsWebAppAsync()
    {
        if (_webAppInstalling) return;
        var core = _current?.WebView.CoreWebView2;
        var src = core?.PageUrl() ?? "";
        if (core == null || !(src.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            || _current!.ShowingPortal || _current.ShowingStealthStart)
        {
            RetroMessage.Show(this, "アプリとしてインストールできるのは、http:// または https:// のページだけです。\n\nインストールしたいサイトを開いてから、もう一度お試しください。", "アプリとしてインストール");
            return;
        }
        if (IsStealth)
        {
            // アプリは通常のプロファイルで開くので、Stealth のログインの状態は引き継げない
            if (!RetroMessage.Show(this, "Stealth ウィンドウからインストールしたアプリは、通常のウィンドウと同じ状態（Cookie・ログイン）で開きます。\n\nインストールしますか？", "アプリとしてインストール", true))
                return;
        }

        _webAppInstalling = true;
        try
        {
            WebAppInfo info;
            System.Windows.Media.Imaging.BitmapSource? icon;
            System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            try
            {
                info = await WebAppInstaller.CollectAsync(core);
                icon = await WebAppInstaller.LoadIconAsync(info.IconUrls, Uri.TryCreate(info.StartUrl, UriKind.Absolute, out var startUri) ? startUri : null);
            }
            finally { System.Windows.Input.Mouse.OverrideCursor = null; }

            var existing = WebAppStore.FindByUrl(info.StartUrl, info.Scope);
            var dlg = new WebAppInstallWindow(existing?.Name ?? WebAppInstaller.CleanName(info.Name), info.StartUrl, icon, existing != null) { Owner = this };
            if (dlg.ShowDialog() != true) return;

            var app = new WebAppEntry
            {
                Id = existing?.Id ?? WebAppStore.NewId(),
                Name = dlg.AppName,
                StartUrl = info.StartUrl,
                Scope = info.Scope,
                ThemeColor = info.ThemeColor,
                InstalledAt = existing?.InstalledAt ?? DateTime.Now,
                Left = existing?.Left ?? 0, Top = existing?.Top ?? 0,
                Width = existing?.Width ?? 0, Height = existing?.Height ?? 0,
                Maximized = existing?.Maximized ?? false,
            };
            byte[]? ico = null;
            try { if (icon != null) ico = WebAppInstaller.ToIco(icon); }
            catch (Exception ex) { Program.LogIgnored("MainWindow.WebAppInstall.ToIco", ex); }   // アイコンが作れなければ、NetCompass のアイコンを使う

            try
            {
                // 開いているアプリのウィンドウは、新しい名前・アイコンで開き直す
                foreach (var w in Application.Current.Windows.OfType<WebAppWindow>().Where(w => w.Entry.Id == app.Id).ToList()) w.Close();
                WebAppInstaller.Install(app, ico, dlg.AddStartMenu, dlg.AddDesktop, existing?.Name);
            }
            catch (Exception ex)
            {
                RetroMessage.Show(this, "インストールできませんでした。\n\n" + ex.GetBaseException().Message, "アプリとしてインストール");
                return;
            }
            WebAppWindow.Open(app.Id);
        }
        finally { _webAppInstalling = false; }
    }

    private void WebAppMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (e.OriginalSource != WebAppMenu) return;
        WebAppMenu.Items.Clear();
        var apps = WebAppStore.All();
        if (apps.Count == 0)
        {
            WebAppMenu.Items.Add(new MenuItem { Header = "(なし)", IsEnabled = false });
            return;
        }
        foreach (var app in apps)
        {
            var icon = WebAppInstaller.LoadSavedIcon(app.Id);
            var item = new MenuItem
            {
                Header = app.Name.Replace("_", "__"),
                ToolTip = app.StartUrl,
                Icon = icon != null ? new Image { Source = icon, Width = 16, Height = 16 } : null,
            };
            var open = new MenuItem { Header = "開く(_O)" };
            open.Click += (_, _) => WebAppWindow.Open(app.Id);
            var remove = new MenuItem { Header = "アンインストール(_U)..." };
            remove.Click += (_, _) =>
            {
                if (!RetroMessage.Show(this, $"「{app.Name}」をアンインストールしますか？\n\nスタートメニューとデスクトップのショートカットも削除します。\nサイトのデータ（Cookie・ログインの状態）は、ブラウザーと共通なので残ります。", "アプリのアンインストール", true))
                    return;
                try { WebAppInstaller.Uninstall(app); }
                catch (Exception ex) { RetroMessage.Show(this, "アンインストールできませんでした。\n\n" + ex.GetBaseException().Message, "アプリのアンインストール"); }
            };
            item.Items.Add(open);
            item.Items.Add(remove);
            WebAppMenu.Items.Add(item);
        }
    }
}
