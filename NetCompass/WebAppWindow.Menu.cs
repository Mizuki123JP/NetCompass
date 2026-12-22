using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>アプリのウィンドウの右クリックメニューと、MiniView との行き来</summary>
public partial class WebAppWindow
{
    private BrowserTab? _tab;
    private MiniViewWindow? _mini;   // MiniView に出している間だけ入る（その間、このウィンドウは隠す）
    private bool _webGone;           // WebView2 を MiniView 側で破棄した

    private void OpenMini(bool videoOnly) => AsyncHandler.Run(async () =>
    {
        var core = _web.CoreWebView2;
        if (core == null || _tab == null || _mini != null) return;
        if (videoOnly && !(await core.ExecuteScriptAsync(VideoOnlyScript.Detect)).Contains("yes"))
        {
            RetroMessage.Show(this, "このページに再生できる動画が見つかりません", Entry.Name);
            return;
        }
        if (_mini != null || !IsLoaded) return;   // 待っている間に状態が変わった
        var from = MainWindow.ScreenRectDip(Host) ?? new Rect(Left, Top, ActualWidth, ActualHeight);
        _tab.Title = Entry.Name;
        _tab.Favicon = Icon;
        Host.Children.Remove(_web);
        _mini = MiniViewWindow.Open(_tab, from, this, null, videoOnly);
        Hide();
    }, "WebAppWindow.OpenMini");

    /// <summary>MiniView の「元に戻す」：このウィンドウを出し直す（WebView2 は ReturnFromMini で受け取る）</summary>
    internal Rect? ShowForReturn()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        UpdateLayout();
        return MainWindow.ScreenRectDip(Host);
    }

    internal void ReturnFromMini()
    {
        _mini = null;
        _web.Visibility = Visibility.Visible;
        if (!Host.Children.Contains(_web)) Host.Children.Add(_web);
        Activate();
        _web.Focus();
    }

    /// <summary>MiniView が「閉じる」で閉じられた：アプリごと閉じる</summary>
    internal void CloseFromMini()
    {
        _mini = null;
        _webGone = true;
        Dispatcher.BeginInvoke(new Action(Close));
    }

    private void Mini_Click(object s, RoutedEventArgs e) => OpenMini(false);

    private void Zoom(double factor) => _web.ZoomFactor = Math.Clamp(factor, 0.25, 5);

    private void ShowMenu(CoreWebView2 core, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        e.Handled = true;
        var t = e.ContextMenuTarget;
        var mini = _mini;
        var cm = new ContextMenu
        {
            Style = (Style)FindResource("NcContextMenu"),
            Placement = PlacementMode.MousePoint,
            PlacementTarget = mini != null ? mini : this,
        };
        bool finished = false;
        void Finish(int? commandId = null)
        {
            if (finished) return;
            finished = true;
            if (commandId != null) e.SelectedCommandId = commandId.Value;
            deferral.Complete();
        }
        cm.Closed += (_, _) => Finish();

        void Sep() { if (cm.Items.Count > 0 && cm.Items[^1] is not Separator) cm.Items.Add(new Separator()); }
        void Add(string header, Action act, string gesture = "", bool enabled = true, ItemsControl? parent = null)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
            mi.Click += (_, _) => { Finish(); act(); };
            (parent ?? cm).Items.Add(mi);
        }
        // WebView2 側の本来の機能を、見た目だけオリジナルで呼び出す（使えないページでは出ない）
        void Native(string header, string name, string gesture = "")
        {
            var it = e.MenuItems.FirstOrDefault(m => m.Name == name);
            if (it == null) return;
            var mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = it.IsEnabled };
            int id = it.CommandId;
            mi.Click += (_, _) => Finish(id);
            cm.Items.Add(mi);
        }
        void Copy(string text)
        {
            try { Clipboard.SetText(text); } catch (Exception ex) { Program.LogIgnored("WebAppWindow.Copy", ex); }
        }
        void OpenTab(string url) => NetCompass.App.OpenExternal(new List<string> { url });

        if (mini != null)
        {
            Add("アプリのウィンドウに戻す", () => mini.RestoreToMain());
            Add(mini.IsVideoOnly ? "ページ全体を表示" : "動画のみ表示", () => mini.SetVideoOnly(!mini.IsVideoOnly));
            var corners = new MenuItem { Header = "四隅へ移動" };
            foreach (var (label, corner) in new[] { ("左上", MiniCorner.TopLeft), ("右上", MiniCorner.TopRight), ("左下", MiniCorner.BottomLeft), ("右下", MiniCorner.BottomRight) })
                Add(label, () => mini.SnapToCorner(corner), parent: corners);
            cm.Items.Add(corners);
            Sep();
        }

        if (t.HasLinkUri)
        {
            var uri = t.LinkUri;
            if (UrlHelper.CanOpenLink(uri, core.PageUrl()))
            {
                Add("リンクを開く", () => core.Navigate(uri));
                Add("NetCompass のタブで開く", () => OpenTab(uri));
            }
            Add("リンクのアドレスをコピー", () => Copy(uri));
            Sep();
        }

        if (t.Kind == CoreWebView2ContextMenuTargetKind.Image)
        {
            Native("画像をコピー", "copyImage");
            Native("画像のアドレスをコピー", "copyImageLocation");
            Native("画像を保存...", "saveImageAs");
            Sep();
        }
        else if (t.Kind is CoreWebView2ContextMenuTargetKind.Video or CoreWebView2ContextMenuTargetKind.Audio)
        {
            Native("ループ再生", "loop");
            Native("コントロールを表示", "showControls");
            Native("名前を付けて保存...", "saveMediaAs");
            if (t.HasSourceUri && t.SourceUri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var src = t.SourceUri;
                Add("メディアのアドレスをコピー", () => Copy(src));
            }
            if (mini == null && t.Kind == CoreWebView2ContextMenuTargetKind.Video) Add("MiniViewで再生", () => OpenMini(true), "Ctrl+Shift+Y");
            Sep();
        }

        if (t.IsEditable)
        {
            Native("元に戻す", "undo", "Ctrl+Z");
            Sep();
            Native("切り取り", "cut", "Ctrl+X");
            Native("コピー", "copy", "Ctrl+C");
            Native("貼り付け", "paste", "Ctrl+V");
            Native("すべて選択", "selectAll", "Ctrl+A");
            Sep();
        }
        else if (t.HasSelection)
        {
            var text = (t.SelectionText ?? "").Trim();
            Native("コピー", "copy", "Ctrl+C");
            if (text.Length > 0)
            {
                var shown = text.Replace('\r', ' ').Replace('\n', ' ');
                if (shown.Length > 16) shown = shown[..16] + "...";
                Add("「" + shown + "」を検索", () => OpenTab(NetCompass.App.Settings.SearchTemplate.Replace("{q}", Uri.EscapeDataString(text))));
            }
            Sep();
        }

        if (!t.HasLinkUri && !t.IsEditable && !t.HasSelection && t.Kind == CoreWebView2ContextMenuTargetKind.Page)
        {
            Add("戻る", () => core.GoBack(), "Alt+←", core.CanGoBack);
            Add("進む", () => core.GoForward(), "Alt+→", core.CanGoForward);
            Add("最新の情報に更新", () => core.Reload(), "F5");
            Add("アプリの最初のページへ", () => core.Navigate(Entry.StartUrl), "Alt+Home");
            Sep();
            if (mini == null)
            {
                Add("MiniViewで表示", () => OpenMini(false));
                Add("MiniViewで再生", () => OpenMini(true), "Ctrl+Shift+Y");
            }
            var zoom = new MenuItem { Header = $"拡大・縮小（{Math.Round(_web.ZoomFactor * 100)}%）" };
            Add("拡大", () => Zoom(_web.ZoomFactor * 1.1), "Ctrl++", parent: zoom);
            Add("縮小", () => Zoom(_web.ZoomFactor / 1.1), "Ctrl+-", parent: zoom);
            Add("100% に戻す", () => Zoom(1), "Ctrl+0", parent: zoom);
            cm.Items.Add(zoom);
            Sep();
            Add("このページを NetCompass のタブで開く", OpenInBrowser, "Ctrl+Shift+O");
            Add("ページのアドレスをコピー", () => Copy(core.PageUrl()));
            Add("印刷...", Print, "Ctrl+P");
            Native("名前を付けて保存...", "saveAs", "Ctrl+S");
            Native("すべて選択", "selectAll", "Ctrl+A");
            Sep();
        }

        if (NetCompass.App.Settings.Data.DevToolsEnabled) Add("開発者ツールで調査", () => core.OpenDevToolsWindow(), "F12");
        if (cm.Items.Count > 0 && cm.Items[^1] is Separator) cm.Items.RemoveAt(cm.Items.Count - 1);
        if (cm.Items.Count == 0) { Finish(); return; }
        cm.IsOpen = true;
    }
}
