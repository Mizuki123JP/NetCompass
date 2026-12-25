using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetCompass;

/// <summary>「ヘルプ」→「ショートカット キー一覧」。画面に収まるよう高さを抑えてスクロールでき、上の欄で絞り込める</summary>
public static class ShortcutsWindow
{
    private const CompareOptions Loose =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    public static void Show(Window? owner, string text, string title)
    {
        var app = Application.Current;
        double screenH = SystemParameters.WorkArea.Height;
        var win = new Window
        {
            Style = (Style)app.FindResource("NcWindow"),
            Title = title,
            Width = 600,
            Height = Math.Min(620, screenH * 0.85),
            MinWidth = 360,
            MinHeight = 240,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            FontSize = 12,
        };
        WindowSizeMemory.Attach(win, "ShortcutsWindow");
        win.SetResourceReference(Window.BackgroundProperty, "C_EEF2F8");
        win.SetResourceReference(Window.FontFamilyProperty, "MainFont");

        // 1行に「    」で並べてある項目は、1つずつに分ける（検索で1つだけ出せるように）
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) { lines.Add(""); continue; }
            foreach (var part in line.Split("    ", StringSplitOptions.RemoveEmptyEntries))
                lines.Add(part.Trim());
        }

        var search = new TextBox { Margin = new Thickness(12, 10, 12, 6), Padding = new Thickness(4, 3, 4, 3) };
        var hint = new TextBlock
        {
            Text = "キーや機能の名前で検索（例: メモ、Ctrl+Shift）",
            IsHitTestVisible = false, Opacity = 0.5,
            Margin = new Thickness(19, 14, 12, 0),
        };
        var panel = new StackPanel { Margin = new Thickness(16, 4, 16, 10) };
        var none = new TextBlock { Text = "見つかりませんでした", Opacity = 0.6, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        var blocks = new List<TextBlock>();
        foreach (var l in lines)
        {
            var tb = new TextBlock { Text = l, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            if (l.Length == 0) tb.Height = 8;
            blocks.Add(tb);
            panel.Children.Add(tb);
        }
        panel.Children.Add(none);
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        var ci = CultureInfo.CurrentCulture.CompareInfo;
        search.TextChanged += (_, _) =>
        {
            var words = search.Text.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            int shown = 0;
            foreach (var tb in blocks)
            {
                bool ok = words.Length == 0
                    ? true
                    : tb.Text.Length > 0 && words.All(w => ci.IndexOf(tb.Text, w, Loose) >= 0);
                tb.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
                if (ok && tb.Text.Length > 0) shown++;
            }
            none.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
            scroll.ScrollToTop();
        };

        var close = new Button { Content = "閉じる", Style = (Style)app.FindResource("DialogButton"), IsCancel = true };
        close.Click += (_, _) => win.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 6, 8, 6) };
        buttons.Children.Add(close);
        var bar = new Border { Style = (Style)app.FindResource("Band"), Child = buttons };

        var top = new Grid();
        top.Children.Add(search);
        top.Children.Add(hint);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(top);
        root.Children.Add(scroll);
        win.Content = root;

        // Ctrl+F でも検索欄へ
        win.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); search.SelectAll(); e.Handled = true; }
        };
        win.Loaded += (_, _) => search.Focus();
        SubWindow.Open(win);
    }
}
