using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NetCompass;

public partial class DownloadWindow : Window
{
    private static DownloadWindow? _instance;
    private Point _dragStart;
    private DownloadItem? _dragItem;
    /// <summary>この画面だけの一覧の見え方（検索の絞り込み。App.Downloads そのものは変えない）</summary>
    private readonly System.Windows.Data.ListCollectionView _view = new(App.Downloads);

    /// <summary>すでに開いていれば前面に出し、なければ開く</summary>
    public static void ShowWindow(Window? owner)
    {
        if (_instance == null)
        {
            // 持ち主（Owner）は付けない：付けると、最初に開いたウィンドウ（Stealth など）を閉じたときに、
            // 通常のダウンロードも載っているこの画面まで一緒に閉じてしまうため。owner は互換のために残してある
            _instance = new DownloadWindow();
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
        {
            if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
            _instance.Activate();
        }
    }

    public DownloadWindow()
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        DownloadList.PreviewMouseRightButtonUp += ShowRowMenu;
        // Enter で開く、Delete で一覧から削除（行のボタンにフォーカスがあるときは、ボタンに任せる）
        DownloadList.PreviewKeyDown += (s, e) =>
        {
            if (e.OriginalSource is ButtonBase || SelectedStrict == null) return;
            if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
            else if (e.Key == Key.Delete) { Remove_Click(s, e); e.Handled = true; }
        };
        DownloadList.ItemsSource = _view;
        if (App.Downloads.Count > 0) DownloadList.SelectedIndex = 0;

        // 検索欄：Ctrl+F で移る。Esc は、入力があれば消すだけ（画面は閉じない）。↓ で一覧へ
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
        SearchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; }
            else if (e.Key == Key.Down && DownloadList.Items.Count > 0)
            {
                if (DownloadList.SelectedIndex < 0) DownloadList.SelectedIndex = 0;
                DownloadList.ScrollIntoView(DownloadList.SelectedItem);
                DownloadList.UpdateLayout();
                (DownloadList.ItemContainerGenerator.ContainerFromItem(DownloadList.SelectedItem) as UIElement)?.Focus();
                e.Handled = true;
            }
        };

        // 新しいダウンロードが始まったら自動で選ぶ（未選択のままだとボタンが何も起きないため）
        App.Downloads.CollectionChanged += OnDownloadsChanged;
        Closed += (_, _) => { App.Downloads.CollectionChanged -= OnDownloadsChanged; _view.DetachFromSourceCollection(); };
    }

    /// <summary>ファイル名とアドレスで絞り込む（空白区切りの語をすべて含むもの）</summary>
    private void Search_Changed(object s, TextChangedEventArgs e)
    {
        var terms = SearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _view.Filter = terms.Length == 0 ? null : o => o is DownloadItem d && terms.All(t =>
            d.FileName.Contains(t, StringComparison.OrdinalIgnoreCase)
            || d.SourceUri.Contains(t, StringComparison.OrdinalIgnoreCase)
            || UrlHelper.ToDisplay(d.SourceUri).Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    private void OnDownloadsChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems?.Count > 0)
            DownloadList.SelectedItem = e.NewItems[0];
    }

    // 選択がなければ一番上（最新）のダウンロードを対象にする
    private DownloadItem? Selected
        => DownloadList.SelectedItem as DownloadItem
           ?? DownloadList.Items.OfType<DownloadItem>().FirstOrDefault();   // 検索中は、表示されている中の一番上

    /// <summary>ファイルを消す操作用。選択が無いときは、最新の行に代わらず何もしない</summary>
    private DownloadItem? SelectedStrict => DownloadList.SelectedItem as DownloadItem;

    private void OpenSelected() => OpenItem(Selected);

    private void OpenItem(DownloadItem? d)
    {
        if (d == null) return;
        if (!d.IsCompleted || !File.Exists(d.FilePath))
        {
            RetroMessage.Show(this, "ファイルを開けません。ダウンロードが完了していないか、ファイルが移動または削除されました。", "ダウンロード");
            return;
        }
        // 実行できる種類のファイルは、確認してから開く（「いいえ」なら開かない。場所は「フォルダーを開く」で確認できる）
        if (IsRisky(d.FilePath) &&
            !RetroMessage.Show(this, $"「{d.FileName}」は、開くとプログラムとして実行されるおそれのある種類のファイルです。\n\n信頼できるサイトから、自分でダウンロードしたものだけ開いてください。\n本当に開きますか？\n（中身を確かめたいときは「いいえ」を選び、「フォルダーを開く」で場所を確認できます）", "ダウンロード", true))
            return;
        try { Process.Start(new ProcessStartInfo(d.FilePath) { UseShellExecute = true }); }
        catch (Exception ex) { RetroMessage.Show(this, "ファイルを開けませんでした。\n" + ex.Message, "ダウンロード"); }
    }

    /// <summary>開くと実行・設定変更などが起きるおそれのある拡張子</summary>
    private static readonly HashSet<string> RiskyExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller",
        ".js", ".jse", ".vbs", ".vbe", ".wsf", ".wsh", ".hta", ".ps1", ".psm1", ".psd1", ".ps1xml", ".psc1", ".cpl", ".msc", ".reg", ".inf",
        ".lnk", ".url", ".scf", ".jar", ".gadget", ".application", ".appref-ms", ".xll", ".wll", ".dll", ".sys", ".ocx", ".chm", ".iso", ".vhd", ".vhdx",
        ".jnlp", ".rdp", ".ws", ".wsc", ".msh", ".msh1", ".msh2", ".mshxml", ".msh1xml", ".msh2xml", ".shs", ".shb", ".job", ".xnk",
        ".ade", ".adp", ".mde", ".mda", ".accde", ".iqy", ".slk",
        ".docm", ".xlsm", ".pptm", ".dotm", ".xltm", ".potm", ".ppam", ".xlam", ".sct", ".settingcontent-ms", ".library-ms", ".theme", ".themepack", ".diagcab", ".py", ".pyw",
        ".img", ".msu", ".wsb", ".website", ".search-ms", ".searchconnector-ms",
    };

    internal static bool IsRisky(string path)
    {
        var name = Path.GetFileName(path);
        // ADS（"a.exe:stream" の「:」以降）を除いてから、末尾の空白やドットを取る（付けた名前でも拡張子を見抜く）
        int colon = name.IndexOf(':');
        if (colon >= 0) name = name[..colon];
        name = name.TrimEnd(' ', '.');
        return RiskyExt.Contains(Path.GetExtension(name));
    }

    private void List_PreviewMouseLeftButtonDown(object s, MouseButtonEventArgs e)
    {
        _dragItem = null;
        if (e.ClickCount != 1 || e.OriginalSource is not DependencyObject source) return;
        // 行の操作ボタンやスクロールバーからはドラッグを始めない。
        for (DependencyObject? node = source; node != null && node != DownloadList; node = ParentOf(node))
            if (node is ButtonBase or ScrollBar) return;
        var row = ItemsControl.ContainerFromElement(DownloadList, source) as ListBoxItem;
        if (row?.DataContext is not DownloadItem item) return;
        _dragStart = e.GetPosition(DownloadList);
        _dragItem = item;
    }

    private static DependencyObject? ParentOf(DependencyObject node)
        => node is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);

    private void List_PreviewMouseLeftButtonUp(object s, MouseButtonEventArgs e) => _dragItem = null;

    private void List_PreviewMouseMove(object s, MouseEventArgs e)
    {
        var item = _dragItem;
        if (e.LeftButton != MouseButtonState.Pressed) { _dragItem = null; return; }
        if (item == null) return;
        var now = e.GetPosition(DownloadList);
        if (!DownloadDragPolicy.PassedThreshold(now.X - _dragStart.X, now.Y - _dragStart.Y,
                SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance)) return;
        _dragItem = null;
        try
        {
            var path = item.FilePath;
            if (!DownloadDragPolicy.CanDrag(item.IsCompleted, item.IsFinalizing, path, File.Exists(path))) return;
            // URL や画像の代用ではなく、実ファイルを Windows 標準の FileDrop (CF_HDROP) で渡す。
            var data = new DataObject();
            data.SetFileDropList(new System.Collections.Specialized.StringCollection { Path.GetFullPath(path) });
            e.Handled = true;
            DragDrop.DoDragDrop(DownloadList, data, DragDropEffects.Copy | DragDropEffects.Move);
            // 移動・コピーはドロップ先が行う。キャンセルやアップロードで元ファイルを消さない。
        }
        catch (Exception ex) { Program.LogIgnored("DownloadWindow.DragFile", ex); }
    }

    private void List_DoubleClick(object s, MouseButtonEventArgs e) => OpenSelected();
    private void Open_Click(object s, RoutedEventArgs e) => OpenSelected();

    /// <summary>行の右クリック：その行を選んでから、よく使う操作を出す</summary>
    private void ShowRowMenu(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(DownloadList, source) is not ListBoxItem { DataContext: DownloadItem item }) return;
        DownloadList.SelectedItem = item;
        var cm = new ContextMenu { Style = (Style)FindResource("NcContextMenu") };
        void Add(string header, RoutedEventHandler click, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += click;
            cm.Items.Add(mi);
        }
        Add("開く(_O)", Open_Click, item.CanOpen);
        Add("フォルダーで表示(_F)", Folder_Click);
        Add("URLをコピー(_C)", (_, _) =>
        {
            try { Clipboard.SetText(item.SourceUri); }
            catch (Exception ex) { Program.LogIgnored("DownloadWindow.CopyUrl", ex); }
        }, item.SourceUri.Length > 0);
        bool web = item.SourceUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || item.SourceUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        Add("もう一度ダウンロード(_R)", (_, _) =>
        {
            if (!MainWindow.Redownload(item))
                RetroMessage.Show(this, item.IsStealth ? "Stealth ウィンドウを開いてから、もう一度お試しください。" : "ブラウザーのウィンドウを開いてから、もう一度お試しください。");
        }, web && !item.InProgress);
        cm.Items.Add(new Separator());
        Add("一覧から削除(_D)", Remove_Click);
        Add("ゴミ箱に移動(_T)", Trash_Click, item.IsCompleted && File.Exists(item.FilePath));
        cm.IsOpen = true;
        e.Handled = true;
    }

    private void Folder_Click(object s, RoutedEventArgs e)
    {
        var d = Selected;
        if (d == null) return;
        try
        {
            if (File.Exists(d.FilePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{d.FilePath}\"") { UseShellExecute = true });
            else if (Path.GetDirectoryName(d.FilePath) is string dir && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("DownloadWindow.Folder_Click", ignoredEx1); }
    }

    private void Pause_Click(object s, RoutedEventArgs e) => Selected?.Pause();
    private void Resume_Click(object s, RoutedEventArgs e) => Selected?.Resume();
    private void RowPause_Click(object s, RoutedEventArgs e) => ItemOf(s)?.Pause();
    private void RowResume_Click(object s, RoutedEventArgs e) => ItemOf(s)?.Resume();

    private void Cancel_Click(object s, RoutedEventArgs e)
    {
        // 選択中の行だけを中止する。選択がないときは、進行中のものがちょうど1件のときに限り、それを中止する
        var d = SelectedStrict;
        if (d == null)
        {
            var running = DownloadList.Items.OfType<DownloadItem>().Where(x => x.InProgress).ToList();
            if (running.Count == 1) d = running[0];
        }
        if (d != null && d.InProgress) d.Cancel();
    }

    private static DownloadItem? ItemOf(object s) => (s as FrameworkElement)?.DataContext as DownloadItem;
    private void RowCancel_Click(object s, RoutedEventArgs e) => ItemOf(s)?.Cancel();
    private void RowOpen_Click(object s, RoutedEventArgs e) => OpenItem(ItemOf(s));

    private void Remove_Click(object s, RoutedEventArgs e)
    {
        var d = SelectedStrict;   // 選択がないときに、最新の行を消さない
        if (d == null) return;
        // ダウンロード中の行は、削除すると中止になるので、先に確かめる
        if (d.InProgress && !RetroMessage.Show(this, $"「{d.FileName}」はダウンロード中です。\n中止して、一覧から削除しますか？", "ダウンロード", true)) return;
        // 完了していないものは、途中のファイル（名前.拡張子.ncdownload）が残っていることがある。中止する前に、場所を控えておく
        var leftovers = d.IsCompleted || d.IsFinalizing ? new List<string>() : FindLeftoverWorkFiles(d);
        d.Cancel();
        App.Downloads.Remove(d);
        if (leftovers.Count == 0) return;
        var name = d.FileName;
        if (RetroMessage.Show(this, $"「{name}」の途中のファイルが残っています。\n一緒に削除しますか？\n\n" + string.Join("\n", leftovers.Select(f => Path.GetFileName(f))), "ダウンロード", true))
            DeleteLeftoverWorkFiles(leftovers);
    }

    /// <summary>完了したものを一覧から消す（ファイルは残す。検索中は、表示しているものだけ）。名前を戻せなかったもの（CanOpen が false）は、場所が分かるように残す</summary>
    private void ClearCompleted_Click(object s, RoutedEventArgs e)
    {
        foreach (var d in DownloadList.Items.OfType<DownloadItem>().Where(x => x.CanOpen).ToList()) App.Downloads.Remove(d);
    }

    /// <summary>
    /// 中止・失敗したダウンロードの、途中のファイル（NetCompass が付けた「.ncdownload」と、その .crdownload）のうち、いま実際にあるもの。
    /// 拡張子が .ncdownload でないもの（完成品や、ほかのファイル）は、対象にしない
    /// </summary>
    private static List<string> FindLeftoverWorkFiles(DownloadItem d)
    {
        var found = new List<string>();
        try
        {
            var p = d.FilePath;
            if (string.IsNullOrEmpty(p) || !p.EndsWith(DownloadItem.WorkExt, StringComparison.OrdinalIgnoreCase)) return found;
            if (File.Exists(p)) found.Add(p);
            if (File.Exists(p + ".crdownload")) found.Add(p + ".crdownload");
        }
        catch (Exception ex) { Program.LogIgnored("DownloadWindow.FindLeftoverWorkFiles", ex); }
        return found;
    }

    /// <summary>途中のファイルを消す。中止した直後は、まだ受け取りが掴んでいることがあるので、少し待って何度かやり直す（画面は止めない）</summary>
    private static void DeleteLeftoverWorkFiles(List<string> files)
    {
        _ = Task.Run(async () =>
        {
            foreach (var f in files)
            {
                for (int i = 0; i < 10; i++)
                {
                    try { if (File.Exists(f)) File.Delete(f); break; }
                    catch (Exception ex) { Program.LogIgnored("DownloadWindow.DeleteLeftover", ex); await Task.Delay(300); }
                }
            }
        });
    }

    private void Trash_Click(object s, RoutedEventArgs e)
    {
        var d = SelectedStrict;
        if (d == null)
        {
            RetroMessage.Show(this, "ごみ箱に移動するダウンロードを、一覧から選んでください。", "ダウンロード");
            return;
        }
        TrashItem(d);
    }

    /// <summary>ダウンロードしたファイルをごみ箱に移動し、一覧からも消す</summary>
    private void TrashItem(DownloadItem? d)
    {
        if (d == null) return;
        if (!d.IsCompleted)
        {
            RetroMessage.Show(this, "ダウンロードが完了したファイルだけ削除できます。", "ダウンロード");
            return;
        }
        if (!File.Exists(d.FilePath))
        {
            RetroMessage.Show(this, "ファイルが見つかりません。移動または削除された可能性があります。", "ダウンロード");
            return;
        }
        if (!RetroMessage.Show(this, $"「{d.FileName}」をごみ箱に移動しますか？", "ダウンロード", true)) return;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(d.FilePath,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            App.Downloads.Remove(d);
        }
        catch (Exception ex) { RetroMessage.Show(this, "ごみ箱に移動できませんでした。\n" + ex.Message, "ダウンロード"); }
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
