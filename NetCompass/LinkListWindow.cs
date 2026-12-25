using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace NetCompass;

/// <summary>ツール → ページ内のリンク一覧 / ページ内の画像一覧 の画面（同じ画面を使い回す）。開いた時点のページから集めたリンクを、検索しながら見られる。
/// 表示するだけで、保存も送信もしない。開くのは http / https のリンクだけ（mailto: などはコピーだけできる）</summary>
public sealed class LinkListWindow : Window
{
    /// <summary>一覧の1行。画像一覧のときだけ、プレビュー（Thumb）を後から入れる</summary>
    public sealed class LinkItem : INotifyPropertyChanged
    {
        private BitmapSource? _thumb;
        private string _placeholder = "";
        public LinkItem(string text, string url) { Text = text; Url = url; }
        public string Text { get; }
        public string Url { get; }
        public BitmapSource? Thumb { get => _thumb; set { _thumb = value; Changed(nameof(Thumb)); } }
        /// <summary>プレビューが出るまで（または出せないとき）に、代わりに見せる文字</summary>
        public string Placeholder { get => _placeholder; set { _placeholder = value; Changed(nameof(Placeholder)); } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private const int OpenLimit = 10;   // 一度に新しいタブで開く数の上限（開きすぎ防止）

    private readonly MainWindow _owner;
    private readonly List<LinkItem> _items;
    private readonly ICollectionView _view;
    private readonly ListView _list;
    private readonly TextBox _search;
    private readonly TextBlock _count;
    private readonly MediaSource? _thumbSource;   // 画像一覧のときだけ。ページと同じ Cookie・Referer で画像を取りにいく
    private readonly CancellationTokenSource _closed = new();

    internal LinkListWindow(MainWindow owner, List<LinkItem> items,
        string title = "ページ内のリンク一覧", string textHeader = "リンクの文字", string urlHeader = "アドレス",
        MediaSource? thumbSource = null)
    {
        _owner = owner;
        _items = items;
        _thumbSource = thumbSource;

        var app = Application.Current;
        Style = (Style)app.FindResource("NcWindow");
        Title = title;
        Width = 900; Height = 560; MinWidth = 520; MinHeight = 300;
        WindowSizeMemory.Attach(this);
        ShowInTaskbar = false; Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontSize = 12;
        SetResourceReference(BackgroundProperty, "C_EEF2F8");
        SetResourceReference(FontFamilyProperty, "MainFont");

        // 上：検索欄
        _search = new TextBox { BorderThickness = new Thickness(0), Margin = new Thickness(3, 2, 3, 2) };
        _search.TextChanged += (_, _) => { _view!.Refresh(); UpdateCount(); };
        var box = new Border { BorderThickness = new Thickness(1), Child = _search };
        box.SetResourceReference(Border.BackgroundProperty, "C_FFFFFF");
        box.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        var label = new TextBlock { Text = "文字やアドレスで絞り込み:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var topGrid = new Grid { Margin = new Thickness(10, 7, 10, 7) };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(box, 1);
        topGrid.Children.Add(label);
        topGrid.Children.Add(box);
        var top = new Border { Style = (Style)app.FindResource("Band"), Child = topGrid };

        // 真ん中：一覧
        var grid = new GridView();
        if (thumbSource != null)
        {
            // プレビュー欄（画像一覧のとき）。出るまでは「読み込み中」、出せないときは理由の文字を見せる
            var cell = new FrameworkElementFactory(typeof(Grid));
            cell.SetValue(WidthProperty, 80.0);
            cell.SetValue(HeightProperty, 60.0);
            var holder = new FrameworkElementFactory(typeof(TextBlock));
            holder.SetBinding(TextBlock.TextProperty, new Binding(nameof(LinkItem.Placeholder)));
            holder.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            holder.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            holder.SetValue(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.Gray);
            holder.SetValue(TextBlock.FontSizeProperty, 11.0);
            var img = new FrameworkElementFactory(typeof(Image));
            img.SetBinding(Image.SourceProperty, new Binding(nameof(LinkItem.Thumb)));
            img.SetValue(Image.StretchProperty, System.Windows.Media.Stretch.Uniform);
            cell.AppendChild(holder);
            cell.AppendChild(img);
            grid.Columns.Add(new GridViewColumn { Header = "プレビュー", Width = 96, CellTemplate = new DataTemplate { VisualTree = cell } });
        }
        grid.Columns.Add(new GridViewColumn { Header = textHeader, Width = thumbSource != null ? 260 : 330, DisplayMemberBinding = new Binding(nameof(LinkItem.Text)) });
        grid.Columns.Add(new GridViewColumn { Header = urlHeader, Width = 520, DisplayMemberBinding = new Binding(nameof(LinkItem.Url)) });
        _list = new ListView { View = grid, BorderThickness = new Thickness(0), SelectionMode = SelectionMode.Extended, ItemsSource = _items };
        _list.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_list, d) is ListViewItem) OpenSelected();
        };
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; } };
        _view = CollectionViewSource.GetDefaultView(_items);
        _view.Filter = o =>
        {
            var q = _search.Text.Trim();
            if (q.Length == 0) return true;
            var it = (LinkItem)o;
            return it.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase) || it.Url.Contains(q, StringComparison.OrdinalIgnoreCase);
        };

        // 下：件数とボタン
        _count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
        var open = Btn("新しいタブで開く(_O)", (_, _) => OpenSelected());
        var copyOne = Btn("アドレスをコピー(_C)", (_, _) => CopyAddresses(selectedOnly: true));
        var copyAll = Btn("表示中のアドレスをすべてコピー(_A)", (_, _) => CopyAddresses(selectedOnly: false));
        var close = Btn("閉じる(_X)", (_, _) => Close());
        close.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { open, copyOne, copyAll, close }) buttons.Children.Add(b);
        var bottomGrid = new Grid { Margin = new Thickness(8, 4, 8, 4) };
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition());
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        bottomGrid.Children.Add(_count);
        bottomGrid.Children.Add(buttons);
        var bottom = new Border { Style = (Style)app.FindResource("Band"), BorderThickness = new Thickness(0, 1, 0, 0), Child = bottomGrid };

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(_list);
        Content = root;

        UpdateCount();
        Closed += (_, _) => _closed.Cancel();
        Loaded += (_, _) =>
        {
            _search.Focus();
            if (_thumbSource != null) AsyncHandler.Run(LoadThumbsAsync, "LinkListWindow.Thumbs");
        };
    }

    private const int ThumbLimit = 300;   // プレビューを取りにいく数の上限（重くならないように）

    /// <summary>画像のプレビューを、4つずつ並べて取りにいく。取れなかったものは、理由の文字を出す（一覧そのものは使える）</summary>
    private async Task LoadThumbsAsync()
    {
        var src = _thumbSource;
        if (src == null) return;
        foreach (var it in _items) it.Placeholder = "読み込み中";
        using var slots = new SemaphoreSlim(4);
        await Task.WhenAll(_items.Select(async (it, index) =>
        {
            if (index >= ThumbLimit) { it.Placeholder = "—"; return; }
            await slots.WaitAsync();
            try
            {
                if (_closed.IsCancellationRequested) return;
                if (it.Url.Split('?', '#')[0].EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) { it.Placeholder = "SVG"; return; }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var resp = await src.GetAsync(it.Url, timeout.Token);
                if (!resp.IsSuccessStatusCode) { it.Placeholder = "取得不可"; return; }
                if (resp.Content.Headers.ContentLength > 15_000_000) { it.Placeholder = "大きすぎ"; return; }
                var bytes = await resp.Content.ReadAsByteArrayAsync(timeout.Token);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 160;   // 小さく読む（メモリを節約）
                bmp.StreamSource = new MemoryStream(bytes);
                bmp.EndInit();
                bmp.Freeze();
                it.Thumb = bmp;
            }
            catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
            catch (Exception ex)
            {
                it.Placeholder = "表示不可";
                Program.LogIgnored("LinkListWindow.Thumb", ex);
            }
            finally { slots.Release(); }
        }));
    }

    private static Button Btn(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Style = (Style)Application.Current.FindResource("DialogButton") };
        b.Click += click;
        return b;
    }

    private void UpdateCount()
    {
        int shown = _view.Cast<object>().Count();
        _count.Text = shown == _items.Count ? _items.Count + " 件" : shown + " / " + _items.Count + " 件";
    }

    private static bool IsHttp(string url)
        => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>選んだリンクを、新しいタブで開く（http / https だけ。多すぎるときは先頭から OpenLimit 個まで）</summary>
    private void OpenSelected()
    {
        var urls = _list.SelectedItems.Cast<LinkItem>().Select(i => i.Url).Where(IsHttp).ToList();
        if (urls.Count == 0)
        {
            _count.Text = _list.SelectedItems.Count == 0 ? "開くリンクを選んでください" : "http / https 以外のリンクは、開けません（アドレスのコピーはできます）";
            return;
        }
        foreach (var u in urls.Take(OpenLimit)) _owner.OpenInNewTab(u);
        if (urls.Count > OpenLimit) _count.Text = "一度に開けるのは " + OpenLimit + " 個までです（先頭の " + OpenLimit + " 個を開きました）";
    }

    /// <summary>アドレスを1行に1つずつコピーする。selectedOnly が false のときは、絞り込みで表示中のものすべて</summary>
    private void CopyAddresses(bool selectedOnly)
    {
        var src = selectedOnly ? _list.SelectedItems.Cast<LinkItem>() : _view.Cast<LinkItem>();
        var urls = src.Select(i => i.Url).ToList();
        if (urls.Count == 0) { _count.Text = selectedOnly ? "コピーするリンクを選んでください" : "コピーするリンクがありません"; return; }
        var sb = new StringBuilder();
        foreach (var u in urls) sb.AppendLine(u);
        try { Clipboard.SetText(sb.ToString().TrimEnd()); }
        catch (Exception ex) { Program.LogIgnored("LinkListWindow.CopyAddresses", ex); _count.Text = "コピーできませんでした"; return; }
        _count.Text = urls.Count + " 件のアドレスをコピーしました";
    }
}
