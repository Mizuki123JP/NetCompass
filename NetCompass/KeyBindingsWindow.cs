using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetCompass;

/// <summary>「ヘルプ」→「ショートカット キーのカスタマイズ」。クイックコマンドの一覧に出るコマンドすべてに、好きなキーを割り当てられる</summary>
public static class KeyBindingsWindow
{
    public sealed record Command(string Id, string PathText, string Title, string DefaultKeys);

    private const CompareOptions Loose =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    /// <param name="changed">割り当てを変えたあとに呼ぶ（メニューの表示を更新する）</param>
    public static void Show(Window owner, IReadOnlyList<Command> commands, Action changed)
    {
        var app = Application.Current;
        double savedW = App.Settings.Data.KeyBindingsWinWidth, savedH = App.Settings.Data.KeyBindingsWinHeight;
        var win = new Window
        {
            Style = (Style)app.FindResource("NcWindow"),
            Title = "ショートカット キーのカスタマイズ",
            Width = savedW >= 420 ? Math.Min(savedW, SystemParameters.WorkArea.Width) : 720,
            Height = savedH >= 280 ? Math.Min(savedH, SystemParameters.WorkArea.Height) : Math.Min(640, SystemParameters.WorkArea.Height * 0.85),
            MinWidth = 420,
            MinHeight = 280,
            ResizeMode = ResizeMode.CanResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontSize = 12,
        };
        win.SetResourceReference(Window.BackgroundProperty, "C_EEF2F8");
        win.SetResourceReference(Window.FontFamilyProperty, "MainFont");

        var search = new TextBox { Margin = new Thickness(12, 10, 6, 6), Padding = new Thickness(4, 3, 4, 3) };
        var hint = new TextBlock
        {
            Text = "コマンドの名前やキーで検索（例: タブ、Ctrl+Shift）",
            IsHitTestVisible = false, Opacity = 0.5, Margin = new Thickness(19, 14, 12, 0),
        };
        var note = new TextBlock
        {
            Text = "コマンドを1回クリックで選び、割り当てたいキーをそのまま押すだけで割り当てられます（このウィンドウの Ctrl+F なども、普通に割り当てられます）。検索欄に入力しているときは、キーは入力になります。「キーで探す」を押してキーを押すと、そのキーを使っているコマンドを探せます。割り当てたキーは、もとの操作より優先されます。メニューに新しく加わった機能も、自動でここに並びます。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(12, 0, 12, 6),
        };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.9, Margin = new Thickness(12, 0, 12, 6), MinHeight = 18 };
        string? keyFilter = null;      // 「キーで探す」で選んだキー（null = 使っていない）
        bool waitingKey = false;       // 「キーで探す」で、キーの入力を待っている
        var keyBtn = new Button { Style = (Style)app.FindResource("DialogButton"), MinWidth = 130, Margin = new Thickness(0, 10, 12, 6) };
        void UpdateKeyBtn() => keyBtn.Content = waitingKey ? "キーを押してください…（Esc で中止）"
            : keyFilter != null ? "キー: " + keyFilter + "  ✕" : "キーで探す";
        UpdateKeyBtn();
        var list = new ListBox { Margin = new Thickness(12, 0, 12, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);

        var ci = CultureInfo.CurrentCulture.CompareInfo;

        void Refresh()
        {
            var keepId = (list.SelectedItem as ListBoxItem)?.Tag as string;
            var words = search.Text.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            list.Items.Clear();
            foreach (var c in commands)
            {
                var keys = KeyBindingStore.Effective(c.Id, c.DefaultKeys);
                var hay = c.PathText + " " + c.Title + " " + keys;
                if (keyFilter != null && !KeyBindingStore.Split(keys).Contains(keyFilter)) continue;
                if (words.Length > 0 && !words.All(w => ci.IndexOf(hay, w, Loose) >= 0)) continue;

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 2, 8, 2) };
                if (c.PathText.Length > 0) name.Inlines.Add(new System.Windows.Documents.Run(c.PathText + " › ") { Foreground = System.Windows.Media.Brushes.Gray });
                name.Inlines.Add(new System.Windows.Documents.Run(c.Title));
                bool custom = KeyBindingStore.IsCustomized(c.Id);
                var k = KeyCaps(keys, custom);
                k.Margin = new Thickness(2, 1, 4, 1);
                k.VerticalAlignment = VerticalAlignment.Center;
                if (custom) k.ToolTip = "変更済み（もとのキー: " + (c.DefaultKeys.Length > 0 ? c.DefaultKeys : "なし") + "）";
                Grid.SetColumn(k, 1);
                g.Children.Add(name);
                g.Children.Add(k);
                var item = new ListBoxItem { Content = g, Tag = c.Id };
                list.Items.Add(item);
                if (c.Id == keepId) list.SelectedItem = item;
            }
            if (list.SelectedItem == null && list.Items.Count > 0) list.SelectedIndex = 0;
        }

        Command? Selected() => (list.SelectedItem as ListBoxItem)?.Tag is string id ? commands.FirstOrDefault(c => c.Id == id) : null;

        void Save()
        {
            App.Settings.Save();
            changed();
            Refresh();
        }

        // 選んだコマンドに、押されたキーをそのまま割り当てる。処理したら true
        bool AssignKey(string g)
        {
            var c = Selected();
            if (c == null) return false;
            var err = KeyBindingStore.Validate(g);
            if (err != null)
            {
                // Alt+F4 だけは、押されたことを知らせて止める。それ以外（文字・矢印・Tab など）は通常の操作にまかせる
                if (g == "Alt+F4") { status.Text = err; return true; }
                return false;
            }
            string? takenFrom = null;
            // ほかのコマンドが使っていれば、そちらからは外す
            foreach (var other in commands)
            {
                if (other.Id == c.Id) continue;
                var ks = KeyBindingStore.Split(KeyBindingStore.Effective(other.Id, other.DefaultKeys));
                if (ks.Remove(g))
                {
                    KeyBindingStore.Set(other.Id, string.Join(KeyBindingStore.Separator, ks), other.DefaultKeys);
                    takenFrom = other.Title;
                }
            }
            KeyBindingStore.Set(c.Id, g, c.DefaultKeys);
            Save();
            status.Text = "「" + c.Title + "」に " + g + " を割り当てました。"
                + (takenFrom != null ? "（「" + takenFrom + "」から付け替えました）" : "");
            if (!search.IsKeyboardFocusWithin && list.SelectedItem is ListBoxItem it) { it.Focus(); list.ScrollIntoView(it); }
            return true;
        }

        Button Btn(string text, Action a)
        {
            var b = new Button { Content = text, Style = (Style)app.FindResource("DialogButton"), Margin = new Thickness(0, 0, 6, 0) };
            b.Click += (_, _) => a();
            return b;
        }

        var clear = Btn("割り当てなし", () => { var c = Selected(); if (c == null) return; KeyBindingStore.Set(c.Id, "", c.DefaultKeys); Save(); });
        var reset = Btn("このショートカットを既定に戻す", () => { var c = Selected(); if (c == null) return; KeyBindingStore.Reset(c.Id); Save(); });
        var resetAll = Btn("すべて既定に戻す", () =>
        {
            if (!KeyBindingStore.HasAny) return;
            if (!RetroMessage.Show(win, "変更した " + App.Settings.Data.KeyBindings.Count + " 件のショートカット キーを、すべてもとの割り当てに戻しますか？", "ショートカット キーのカスタマイズ", confirm: true)) return;
            KeyBindingStore.ResetAll();
            Save();
        });
        var close = new Button { Content = "閉じる", Style = (Style)app.FindResource("DialogButton"), IsCancel = true };
        close.Click += (_, _) => win.Close();

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(clear); left.Children.Add(reset); left.Children.Add(resetAll);
        var buttons = new DockPanel { Margin = new Thickness(8, 6, 8, 6), LastChildFill = false };
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        buttons.Children.Add(left);
        var bar = new Border { Style = (Style)app.FindResource("Band"), Child = buttons };

        var searchGrid = new Grid();
        searchGrid.Children.Add(search);
        searchGrid.Children.Add(hint);
        var top = new DockPanel();
        DockPanel.SetDock(keyBtn, Dock.Right);
        top.Children.Add(keyBtn);
        top.Children.Add(searchGrid);
        var head = new StackPanel();
        head.Children.Add(top);
        head.Children.Add(note);
        head.Children.Add(status);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(head);
        root.Children.Add(list);
        win.Content = root;

        search.TextChanged += (_, _) => Refresh();
        // 検索欄に入力しているとき以外は、押されたキーをそのまま割り当てる
        keyBtn.Click += (_, _) =>
        {
            if (keyFilter != null) { keyFilter = null; waitingKey = false; status.Text = ""; Refresh(); }
            else waitingKey = !waitingKey;
            UpdateKeyBtn();
        };
        win.PreviewMouseDown += (_, _) => { if (waitingKey && !keyBtn.IsMouseOver) { waitingKey = false; UpdateKeyBtn(); } };
        win.PreviewKeyDown += (_, e) =>
        {
            if (waitingKey)
            {
                // 「キーで探す」: 押したキーを使っているコマンドだけを出す（Ctrl+F なども、そのまま探せる）
                e.Handled = true;
                var f = KeyBindingStore.FromKeyEvent(e);
                if (f == null) return;
                waitingKey = false;
                if (f != "Esc")
                {
                    keyFilter = f;
                    Refresh();
                    status.Text = list.Items.Count == 0 ? f + " を使っているコマンドはありません。" : f + " を使っているコマンド: " + list.Items.Count + " 件";
                }
                UpdateKeyBtn();
                return;
            }
            if (search.IsKeyboardFocusWithin) return;
            var g = KeyBindingStore.FromKeyEvent(e);
            if (g == null || g == "Esc") return;
            if (AssignKey(g)) e.Handled = true;
        };
        win.Closing += (_, _) =>
        {
            if (win.WindowState != WindowState.Normal) return;
            App.Settings.Data.KeyBindingsWinWidth = Math.Round(win.ActualWidth);
            App.Settings.Data.KeyBindingsWinHeight = Math.Round(win.ActualHeight);
            App.Settings.Save();
        };
        win.Loaded += (_, _) => { if (list.SelectedItem is ListBoxItem it) it.Focus(); };
        Refresh();
        SubWindow.Open(win);
    }

    /// <summary>「Ctrl+Shift+T」を、Ctrl・Shift・T の小さなキーの枠に分けて並べる。複数のキーは「/」でつなぐ</summary>
    private static FrameworkElement KeyCaps(string keys, bool custom)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var list = KeyBindingStore.Split(keys);
        if (list.Count == 0)
        {
            if (custom) row.Children.Add(new TextBlock { Text = "（なし）", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(2, 1, 2, 1) });
            return row;
        }
        var edge = custom ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3B, 0x6E, 0xA8))
                          : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB4, 0xBB, 0xC6));
        // MetroUI では角を丸めず、均一な太さの枠にする（変更したキーはアクセント色）
        bool metro = ThemeManager.IsMetro;
        if (ThemeManager.CurrentAccent is { } accent)
            edge = new System.Windows.Media.SolidColorBrush(custom
                ? (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#" + accent)
                : System.Windows.Media.Color.FromRgb(0xAB, 0xAB, 0xAB));
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) row.Children.Add(new TextBlock { Text = "/", Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            foreach (var part in Tokens(list[i]))
            {
                row.Children.Add(new Border
                {
                    Background = System.Windows.Media.Brushes.White,
                    BorderBrush = edge,
                    BorderThickness = metro ? new Thickness(1) : new Thickness(1, 1, 1, 2),
                    CornerRadius = new CornerRadius(metro ? 0 : 3),
                    Padding = new Thickness(5, 0, 5, 0),
                    Margin = new Thickness(1.5, 0, 1.5, 0),
                    MinWidth = 22,
                    Child = new TextBlock
                    {
                        Text = part, FontSize = 11, TextAlignment = TextAlignment.Center,
                        Foreground = System.Windows.Media.Brushes.Black,
                        FontWeight = custom ? FontWeights.Bold : FontWeights.Normal,
                    },
                });
            }
        }
        return row;
    }

    /// <summary>「Ctrl+Shift+T」→「Ctrl」「Shift」「T」（キー自身が「+」のときも崩さない）</summary>
    private static List<string> Tokens(string g)
    {
        var r = new List<string>();
        foreach (var m in new[] { "Ctrl+", "Shift+", "Alt+" })
            if (g.StartsWith(m, StringComparison.Ordinal) && g.Length > m.Length) { r.Add(m.TrimEnd('+')); g = g[m.Length..]; }
        // Normalize の順（Ctrl → Shift → Alt）と同じ並びで入っているので、1回ずつ見れば足りる
        r.Add(g);
        return r;
    }
}
