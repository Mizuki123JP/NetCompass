using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;

namespace NetCompass;

/// <summary>一覧の1行（アンカー1件の、見た目に出す分）</summary>
internal sealed class AnchorRow
{
    public Anchor A { get; init; } = null!;
    public string Name { get; init; } = "";    // 名前（位置が見つからないものは先頭に ⚠）
    public string Note { get; init; } = "";
    public string Title { get; init; } = "";   // ページのタイトル
    public string Url { get; init; } = "";
    public string Host { get; init; } = "";
    public string Time { get; init; } = "";
    public Visibility NoteVis => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>
/// アンカー一覧（スクラップブック・メモの一覧と同じ見た目）。検索・「切れているものだけ」の絞り込み・並べ替え・
/// 開く・名前とメモの編集・削除・削除の元に戻す ができる
/// </summary>
internal sealed class AnchorWindow : Window
{
    private readonly Stack<List<(Anchor A, int Index)>> _undo = new();

    public AnchorWindow(Action<Anchor> open)
    {
        Title = "アンカー一覧";
        Width = 900; Height = 520; MinWidth = 560; MinHeight = 300;
        FontSize = 12;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "NcWindow");
        SetResourceReference(BackgroundProperty, "C_EEF2F8");
        SetResourceReference(FontFamilyProperty, "MainFont");
        WindowSizeMemory.Attach(this);

        // ── 上の帯：検索 と 並べ替え・絞り込み ──
        var search = new TextBox
        {
            BorderThickness = new Thickness(0), Margin = new Thickness(3, 2, 3, 2),
            ToolTip = "名前・メモ・ページのタイトル・アドレス・本文の文字から探します（空白で区切ると、すべてを含むものだけ）",
        };
        var searchBox = new Border { BorderThickness = new Thickness(1), Child = search };
        searchBox.SetResourceReference(Border.BackgroundProperty, "C_FFFFFF");
        searchBox.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        var sortBox = new ComboBox { MinWidth = 110, VerticalContentAlignment = VerticalAlignment.Center };
        foreach (var name in new[] { "新しい順", "古い順", "名前順", "ページ順", "サイト順" }) sortBox.Items.Add(name);
        sortBox.SelectedIndex = Math.Clamp(App.Settings.Data.AnchorListSort, 0, sortBox.Items.Count - 1);
        var onlyMissing = new CheckBox { Content = "⚠ 切れているものだけ(_M)", Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock { Text = "並べ替え:", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        right.Children.Add(sortBox);
        right.Children.Add(onlyMissing);

        var topGrid = new Grid { Margin = new Thickness(10, 7, 10, 7) };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var searchLabel = new TextBlock { Text = "検索:", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(searchBox, 1);
        Grid.SetColumn(right, 2);
        topGrid.Children.Add(searchLabel);
        topGrid.Children.Add(searchBox);
        topGrid.Children.Add(right);
        var topBand = new Border { Child = topGrid };
        topBand.SetResourceReference(StyleProperty, "Band");

        // ── 一覧 ──
        var list = new ListView { BorderThickness = new Thickness(0), SelectionMode = SelectionMode.Extended };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn
        {
            Header = "アンカー", Width = 330,
            CellTemplate = (DataTemplate)XamlReader.Parse(
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>"
                + "<StackPanel ToolTip='{Binding Note}'>"
                + "<TextBlock Text='{Binding Name}' TextTrimming='CharacterEllipsis'/>"
                + "<TextBlock Text='{Binding Note}' Visibility='{Binding NoteVis}' TextTrimming='CharacterEllipsis' FontSize='10' Opacity='0.6'/>"
                + "</StackPanel></DataTemplate>"),
        });
        gv.Columns.Add(new GridViewColumn
        {
            Header = "ページ", Width = 300,
            CellTemplate = (DataTemplate)XamlReader.Parse(
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>"
                + "<TextBlock Text='{Binding Title}' ToolTip='{Binding Url}' TextTrimming='CharacterEllipsis'/></DataTemplate>"),
        });
        gv.Columns.Add(new GridViewColumn { Header = "サイト", Width = 150, DisplayMemberBinding = new Binding(nameof(AnchorRow.Host)) });
        gv.Columns.Add(new GridViewColumn { Header = "打った日時", Width = 110, DisplayMemberBinding = new Binding(nameof(AnchorRow.Time)) });
        list.View = gv;

        // ── 下の帯：件数 と ボタン ──
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        Button? undoBtn = null;
        void SyncUndo() { if (undoBtn != null) undoBtn.IsEnabled = _undo.Count > 0; }

        void Fill()
        {
            var words = search.Text.Split(new[] { ' ', '\u3000' }, StringSplitOptions.RemoveEmptyEntries);
            var rows = new List<AnchorRow>();
            foreach (var a in AnchorStore.Items)
            {
                if (onlyMissing.IsChecked == true && !a.Missing) continue;
                var hay = (a.Name + " " + a.Note + " " + a.Title + " " + a.Url + " " + a.Text + " " + a.Quote).ToLowerInvariant();
                if (!words.All(w => hay.Contains(w.ToLowerInvariant()))) continue;
                var host = Uri.TryCreate(a.Url, UriKind.Absolute, out var u) ? u.Host : "";
                rows.Add(new AnchorRow
                {
                    A = a, Host = host, Url = a.Url,
                    Title = a.Title.Length > 0 ? a.Title : a.Url,
                    Name = (a.Missing ? "⚠ " : "") + a.Name, Note = a.Note,
                    Time = a.CreatedAt.ToString("yyyy/MM/dd HH:mm"),
                });
            }
            // 並べ替え（0: 新しい順 1: 古い順 2: 名前順 3: ページ順 4: サイト順）
            IEnumerable<AnchorRow> ordered = Math.Max(0, sortBox.SelectedIndex) switch
            {
                1 => rows.OrderBy(r => r.A.CreatedAt),
                2 => rows.OrderBy(r => r.A.Name, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(r => r.A.CreatedAt),
                3 => rows.OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(r => r.A.CreatedAt),
                4 => rows.OrderBy(r => r.Host, StringComparer.OrdinalIgnoreCase).ThenByDescending(r => r.A.CreatedAt),
                _ => rows.OrderByDescending(r => r.A.CreatedAt),
            };
            list.ItemsSource = ordered.ToList();
            count.Text = rows.Count + " 件" + (rows.Count != AnchorStore.Items.Count ? "（全部で " + AnchorStore.Items.Count + " 件）" : "");
        }
        List<Anchor> Selected() => list.SelectedItems.OfType<AnchorRow>().Select(r => r.A).ToList();
        void Open() { if (list.SelectedItem is AnchorRow r) { Close(); open(r.A); } }
        void Edit()
        {
            if (list.SelectedItem is not AnchorRow r) return;
            if (new AnchorEditWindow(r.A) { Owner = this }.ShowDialog() == true) { AnchorStore.Save(); Fill(); }
        }
        void Delete()
        {
            var sel = Selected();
            if (sel.Count == 0) return;
            var batch = sel.Select(a => (a, AnchorStore.Items.IndexOf(a))).OrderBy(t => t.Item2).ToList();
            foreach (var a in sel) AnchorStore.Items.Remove(a);
            _undo.Push(batch);
            AnchorStore.Save();
            Fill();
            SyncUndo();
        }
        void Undo()
        {
            if (_undo.Count == 0) return;
            foreach (var (a, i) in _undo.Pop()) AnchorStore.Items.Insert(Math.Min(i, AnchorStore.Items.Count), a);
            AnchorStore.Save();
            Fill();
            SyncUndo();
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, act) in new (string, Action)[] { ("開く(_O)", Open), ("名前とメモ(_E)...", Edit), ("削除(_D)", Delete), ("元に戻す(_Z)", Undo), ("閉じる(_C)", Close) })
        {
            var b = new Button { Content = text };
            b.SetResourceReference(StyleProperty, "DialogButton");
            b.Click += (_, _) => act();
            if (text.StartsWith("元に戻す")) { undoBtn = b; b.IsEnabled = false; b.ToolTip = "削除したアンカーを戻します（Ctrl+Z）"; }
            if (text.StartsWith("閉じる")) b.IsCancel = true;
            buttons.Children.Add(b);
        }
        var bottomGrid = new Grid { Margin = new Thickness(8, 4, 8, 4) };
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        bottomGrid.Children.Add(count);
        bottomGrid.Children.Add(buttons);
        var bottomBand = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = bottomGrid };
        bottomBand.SetResourceReference(StyleProperty, "Band");
        bottomBand.BorderThickness = new Thickness(0, 1, 0, 0);

        Fill();
        search.TextChanged += (_, _) => Fill();
        onlyMissing.Click += (_, _) => Fill();
        sortBox.SelectionChanged += (_, _) =>
        {
            App.Settings.Data.AnchorListSort = Math.Max(0, sortBox.SelectedIndex);
            App.Settings.Save();
            Fill();
        };
        list.MouseDoubleClick += (_, e) => { if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(list, d) is ListBoxItem) Open(); };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Open();
            else if (e.Key == Key.Delete) Delete();
            else if (e.Key == Key.F2) Edit();
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) Undo();
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(list, 1);
        Grid.SetRow(bottomBand, 2);
        root.Children.Add(topBand);
        root.Children.Add(list);
        root.Children.Add(bottomBand);
        Content = root;
        Loaded += (_, _) => search.Focus();
    }
}
