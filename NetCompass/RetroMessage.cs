using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetCompass;

public enum UpdateChoice { Later, Update, OpenSite }

/// <summary>Windows標準のMessageBoxの代わりに使う、NetCompass風のメッセージ画面</summary>
public static class RetroMessage
{
    public static UpdateChoice ShowUpdateChoice(Window? owner, string message, string title)
    {
        var app = Application.Current;
        var win = new Window
        {
            Style = (Style)app.FindResource("NcWindow"), Title = title, SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 400, MaxWidth = 560, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Owner = owner, WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            FontSize = 12,
        };
        win.SetResourceReference(Window.BackgroundProperty, "C_EEF2F8");
        win.SetResourceReference(Window.FontFamilyProperty, "MainFont");
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 500, Margin = new Thickness(22, 20, 22, 20) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 6, 8, 6) };
        var result = UpdateChoice.Later;
        var style = (Style)app.FindResource("DialogButton");
        void Add(string caption, UpdateChoice choice, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button { Content = caption, Style = style, IsDefault = isDefault, IsCancel = isCancel, Margin = new Thickness(4, 0, 0, 0) };
            button.Click += (_, _) => { result = choice; win.Close(); };
            buttons.Children.Add(button);
        }
        Add("あとで(_L)", UpdateChoice.Later, isCancel: true);
        Add("公式サイトを開く(_W)", UpdateChoice.OpenSite);
        Add("今すぐ更新(_U)", UpdateChoice.Update, isDefault: true);
        var bar = new Border { Style = (Style)app.FindResource("Band"), Child = buttons };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(text);
        win.Content = root;
        win.ShowDialog();
        return result;
    }

    /// <summary>終了の確認の画面に付ける印。開閉しても、終了の判定（App の CheckExit など）の対象にしない</summary>
    public static readonly object ExitConfirmTag = new();

    /// <summary>
    /// 「はい／いいえ」または OK の確認。MetroUI では NetCompass の画面、それ以外や画面を作れないときは Windows 標準の画面
    /// </summary>
    public static bool Ask(string message, bool confirm = true, bool defaultNo = false, MessageBoxImage image = MessageBoxImage.Warning)
    {
        var app = Application.Current;
        if (app != null && app.Dispatcher.CheckAccess() && ThemeManager.IsMetro)
        {
            try
            {
                var owner = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w is not WatchToast);
                return Show(owner, message, confirm: confirm, defaultNo: defaultNo);
            }
            catch (Exception ex) { Program.LogOnly("RetroMessage.Ask", ex); }
        }
        var r = MessageBox.Show(message, "NetCompass", confirm ? MessageBoxButton.YesNo : MessageBoxButton.OK,
            image, !confirm ? MessageBoxResult.OK : defaultNo ? MessageBoxResult.No : MessageBoxResult.Yes);
        return r is MessageBoxResult.Yes or MessageBoxResult.OK;
    }

    public static bool Show(Window? owner, string message, string title = "NetCompass", bool confirm = false, bool defaultNo = false, bool exitConfirm = false)
    {
        if (owner is { IsLoaded: false }) owner = null;   // 閉じた（まだ開いていない）ウィンドウは持ち主にできない
        var app = Application.Current;
        var win = new Window
        {
            Style = (Style)app.FindResource("NcWindow"),
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 340,
            MaxWidth = 540,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            FontSize = 12,
        };

        win.SetResourceReference(Window.BackgroundProperty, "C_EEF2F8");
        if (exitConfirm)
        {
            win.Tag = ExitConfirmTag;
            // 持ち主が無いとき（通知領域から終了するときなど）は、ほかの画面の後ろに隠れないようにする
            if (owner == null) { win.ShowInTaskbar = true; win.Topmost = true; win.Loaded += (_, _) => win.Activate(); }
        }
        win.SetResourceReference(Window.FontFamilyProperty, "MainFont");   // フォントもテーマに追従   // テーマに追従させる（固定色にしない）
        bool result = false;
        var buttonStyle = (Style)app.FindResource("DialogButton");

        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 480,
            Margin = new Thickness(22, 20, 22, 20),
        };

        var ok = new Button { Content = confirm ? "はい(_Y)" : "OK", Style = buttonStyle, IsDefault = !(confirm && defaultNo), IsCancel = !confirm };
        ok.Click += (_, _) => { result = true; win.Close(); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 6, 8, 6) };
        buttons.Children.Add(ok);
        if (confirm)
        {
            var no = new Button { Content = "いいえ(_N)", Style = buttonStyle, IsCancel = true, IsDefault = defaultNo };
            if (defaultNo) win.Loaded += (_, _) => no.Focus();   // Enter を押しただけでは実行されないように
            no.Click += (_, _) => win.Close();
            buttons.Children.Add(no);
        }

        var bar = new Border { Style = (Style)app.FindResource("Band"), Child = buttons };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(text);
        win.Content = root;

        win.ShowDialog();
        return result;
    }
}
