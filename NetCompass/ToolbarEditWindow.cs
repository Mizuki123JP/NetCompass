using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetCompass;

/// <summary>ツールバーの並べ替え・追加・削除（ドラッグ&ドロップ）。変更はすぐに反映して保存する</summary>
internal static class ToolbarEditWindow
{
    /// <summary>ツールバーの右クリックから外す</summary>
    public static void Remove(string id)
    {
        if (id == "address") return;
        var order = ToolbarCatalog.Current();
        if (order.Remove(id)) Save(order);
    }

    private static void Save(List<string> order)
    {
        App.Settings.Data.ToolbarItems = order.ToList();
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>()) w.ApplyToolbarLayout();
    }

    private static ListBoxItem Row(string id)
    {
        FrameworkElement icon;
        var key = id switch
        {
            "history" => "IconDown", "reload" => "IconRefresh", "home" => "IconHome", "search" => "IconSearch",
            "downloads" => "IconDownload", "print" => "IconPrint",
            _ => ToolbarCatalog.All.Any(i => i.Id == id && i.Click != null) ? MetroIcons.ToolKey(id) : null,
        };
        if (key != null)
        {
            var image = new Image { Width = 16, Height = 16 };
            image.SetResourceReference(Image.SourceProperty, key);
            icon = image;
        }
        else icon = new TextBlock
        {
            Text = id switch { "back" => "←", "forward" => "→", "address" => "▭", _ => "│" },
            Width = 16, TextAlignment = TextAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = ToolbarCatalog.NameOf(id), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var item = new ListBoxItem { Content = row, Tag = id };
        System.Windows.Automation.AutomationProperties.SetName(item, ToolbarCatalog.NameOf(id));
        return item;
    }

    public static void Show(Window owner)
    {
        var used = new ListBox { Height = 320, AllowDrop = true };
        var unused = new ListBox { Height = 320, AllowDrop = true };
        var order = ToolbarCatalog.Current();

        MetroIcons.EnsureToolIcons();
        var filter = new TextBox { Margin = new Thickness(0, 0, 0, 4), ToolTip = "名前で絞り込み" };

        void Fill()
        {
            used.Items.Clear();
            unused.Items.Clear();
            foreach (var id in order) used.Items.Add(Row(id));
            var word = filter.Text.Trim();
            bool Match(string name) => name.Contains(word, StringComparison.CurrentCultureIgnoreCase);
            if (Match("区切り線"))
            {
                int n = 1;
                while (order.Contains("sep" + n)) n++;
                unused.Items.Add(Row("sep" + n));
            }
            foreach (var item in ToolbarCatalog.All)
                if (!order.Contains(item.Id) && Match(item.Name)) unused.Items.Add(Row(item.Id));
        }
        void Commit()
        {
            Save(order);
            Fill();
        }
        void Put(string id, int index)   // index < 0 ならツールバーから外す
        {
            order = ToolbarCatalog.Current();   // 画面を開いたまま右クリックで外した分を反映する
            int from = order.IndexOf(id);
            if (index < 0)
            {
                if (id == "address" || from < 0) return;
                order.RemoveAt(from);
            }
            else
            {
                if (from >= 0) { order.RemoveAt(from); if (from < index) index--; }
                order.Insert(Math.Min(index, order.Count), id);
            }
            Commit();
        }
        static ListBoxItem? ItemAt(ListBox list, object source)
            => source is DependencyObject d ? ItemsControl.ContainerFromElement(list, d) as ListBoxItem : null;

        foreach (var list in new[] { used, unused })
        {
            Point start = default;
            ListBoxItem? pressed = null;
            list.PreviewMouseLeftButtonDown += (_, e) => { start = e.GetPosition(list); pressed = ItemAt(list, e.OriginalSource); };
            list.PreviewMouseMove += (_, e) =>
            {
                if (pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
                if (Math.Abs(e.GetPosition(list).Y - start.Y) < 5 && Math.Abs(e.GetPosition(list).X - start.X) < 5) return;
                var id = (string)pressed.Tag;
                pressed = null;
                DragDrop.DoDragDrop(list, new DataObject("NetCompass.ToolbarItem", id), DragDropEffects.Move);
            };
            list.Drop += (_, e) =>
            {
                if (e.Data.GetData("NetCompass.ToolbarItem") is not string id) return;
                int index = -1;
                if (list == used)
                {
                    var target = ItemAt(used, e.OriginalSource);
                    index = target == null ? order.Count
                        : used.Items.IndexOf(target) + (e.GetPosition(target).Y > target.ActualHeight / 2 ? 1 : 0);
                }
                Put(id, index);
                e.Handled = true;
            };
        }
        used.MouseDoubleClick += (_, e) => { if (ItemAt(used, e.OriginalSource) is { } i) Put((string)i.Tag, -1); };
        unused.MouseDoubleClick += (_, e) => { if (ItemAt(unused, e.OriginalSource) is { } i) Put((string)i.Tag, order.Count); };

        var grid = new Grid { Margin = new Thickness(14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        StackPanel Column(int column, string title, ListBox list)
        {
            var p = new StackPanel();
            p.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 4) });
            p.Children.Add(list);
            Grid.SetColumn(p, column);
            grid.Children.Add(p);
            return p;
        }
        filter.TextChanged += (_, _) => Fill();
        var left = Column(0, "ツールバー（上から順に左→右）", used);
        var right = Column(2, "追加できる項目（下の欄で絞り込み）", unused);
        right.Children.Insert(1, filter);
        unused.Height = used.Height - 28;
        var win = new Window
        {
            Style = (Style)Application.Current.FindResource("NcWindow"),
            Title = "ツールバーのカスタマイズ",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontSize = 12,
            Content = grid,
        };
        left.Children.Add(new TextBlock { Text = "ドラッグで移動・追加・削除できます。ダブルクリックでも追加・削除できます。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        // 環境設定と同じく「初期状態に戻す」は左下。右下は閉じる
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
        var reset = new Button { Content = "初期状態に戻す", Style = (Style)win.FindResource("DialogButton"), Margin = new Thickness(0) };
        reset.Click += (_, _) => { order = ToolbarCatalog.Default.ToList(); Commit(); };
        var close = new Button { Content = "閉じる", Style = (Style)win.FindResource("DialogButton"), Margin = new Thickness(0), IsCancel = true };
        DockPanel.SetDock(reset, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(reset);
        bottom.Children.Add(close);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bottom, 1);
        Grid.SetColumnSpan(bottom, 3);
        grid.Children.Add(bottom);
        Fill();
        SubWindow.Open(win);
    }
}
