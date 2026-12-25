using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

public partial class MainWindow
{
    private Dictionary<string, FrameworkElement>? _toolItems;

    /// <summary>設定の並びに合わせてツールバーを組み直す（並びの中の "address" より前が左側）</summary>
    internal void ApplyToolbarLayout()
    {
        if (_toolItems == null)
        {
            _toolItems = new()
            {
                ["back"] = BackBtn, ["forward"] = ForwardBtn, ["history"] = HistoryBtn,
                ["reload"] = (FrameworkElement)RefreshBtn.Parent, ["home"] = HomeBtn,
                ["downloads"] = DownloadsBtn, ["print"] = PrintBtn,
            };
            MetroIcons.EnsureToolIcons();
            foreach (var item in ToolbarCatalog.All)
            {
                if (item.Click == null) continue;
                // 最初からあるボタンと同じく画像のアイコンにする（色がテーマに合わせて変わる）
                var icon = new Image { Style = (Style)FindResource("IconImg") };
                icon.SetResourceReference(Image.SourceProperty, MetroIcons.ToolKey(item.Id));
                var button = new Button { Style = HomeBtn.Style, ToolTip = item.Name, Content = icon };
                System.Windows.Automation.AutomationProperties.SetName(button, item.Name);
                var click = item.Click;
                button.Click += (s, _) => click(this, s, new RoutedEventArgs());
                ToolTipService.SetShowOnDisabled(button, true);
                _toolItems[item.Id] = button;
            }
            ToolBarBorder.MouseRightButtonUp += ToolBar_RightClick;
            StartToolStateTimer();
        }
        var order = ToolbarCatalog.Current();
        NavPanel.Children.Clear();
        ToolRightPanel.Children.Clear();
        ToolRightPanel.Children.Add(SyncScrollButton);
        int address = order.IndexOf("address"), search = order.IndexOf("search");
        foreach (var id in order.Where(ToolbarCatalog.IsSeparator))
            if (!_toolItems.ContainsKey(id)) _toolItems[id] = NewSeparator();
        for (int i = 0; i < order.Count; i++)
            if (_toolItems.TryGetValue(order[i], out var e)) (i < address ? NavPanel : ToolRightPanel).Children.Add(e);
        ToolRightPanel.Children.Add(MenuMoreBtn);

        // 検索バーは、アドレスバーの左か右に置く
        bool searchLeft = search >= 0 && search < address;
        var columns = ((Grid)AddressBorder.Parent).ColumnDefinitions;
        Grid.SetColumn(AddressBorder, searchLeft ? 2 : 1);
        Grid.SetColumn(SearchBorder, searchLeft ? 1 : 2);
        columns[1].Width = searchLeft ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        columns[2].Width = searchLeft ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        SearchBorder.Visibility = search >= 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolBar_SizeChanged(this, null!);
        UpdateToolStates();
    }

    private static Border NewSeparator()
    {
        // 左右の余白も右クリックできるように、透明な枠で包む
        var line = new Border { Width = 1, Height = 18 };
        line.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        return new Border { Child = line, Padding = new Thickness(5, 0, 5, 0), Background = System.Windows.Media.Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
    }

    private void ToolBar_RightClick(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        // アドレスバー・検索バー・履歴の一覧は、それぞれの操作を優先する
        if (AddressBorder.IsMouseOver || SearchBorder.IsMouseOver || HistoryPopup.IsOpen || _toolItems == null) return;
        // 薄くなったボタンはクリックを受け取らないので、位置で調べる
        var id = ToolbarCatalog.Current().FirstOrDefault(k => _toolItems.TryGetValue(k, out var el) && el.IsVisible
            && new Rect(el.RenderSize).Contains(e.GetPosition(el)));
        var menu = new ContextMenu { Style = (Style)FindResource("NcContextMenu"), Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        if (id != null)
        {
            var remove = new MenuItem { Header = "ツールバーから外す(_R)" };
            remove.Click += (_, _) => ToolbarEditWindow.Remove(id);
            menu.Items.Add(remove);
        }
        var edit = new MenuItem { Header = "ツールバーのカスタマイズ(_C)..." };
        edit.Click += (_, _) => ToolbarEditWindow.Show(this);
        menu.Items.Add(edit);
        menu.IsOpen = true;
        e.Handled = true;
    }

    // タブ・分割・拡大率などは変わるきっかけが多いので、短い間隔でまとめて確かめる
    private void StartToolStateTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => UpdateToolStates();
        Closed += (_, _) => timer.Stop();
        timer.Start();
    }

    /// <summary>いまは使えないボタンを薄くする</summary>
    private void UpdateToolStates()
    {
        if (_toolItems == null) return;
        void Set(string id, Func<bool> usable)
        {
            if (!_toolItems.TryGetValue(id, out var el) || el.Parent == null) return;
            try { el.IsEnabled = usable(); }
            catch (Exception ex) { Program.LogIgnored("MainWindow.UpdateToolStates", ex); el.IsEnabled = true; }
        }
        Set("reopen", () => _closed.Count > 0);
        Set("splitright", () => _current != null && _tabs.Count >= 2);
        Set("splitbottom", () => _current != null && _tabs.Count >= 2);
        Set("splitclose", () => _splitA != null);
        Set("zoomreset", () => _current is { } t && Math.Abs(CurrentZoom(t) - 1.0) > 0.001);
        Set("hidereset", () => _current?.WebView.CoreWebView2 is { } core
            && HideHost(core.PageUrl()) is { } host && HideStore.Get(host).Count > 0);
    }
}
