using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NetCompass;

/// <summary>公式から受信したお知らせの一覧・詳細・受信設定。</summary>
public partial class AnnouncementWindow : Window
{
    private sealed class Row
    {
        public AnnouncementEntry Entry { get; init; } = new();
        public string StateText { get; init; } = "";
        public string Time { get; init; } = "";
        public string Severity { get; init; } = "";
        public string Title { get; init; } = "";
    }

    private bool _initializing = true;
    private bool _refreshing;
    private bool _closed;

    public AnnouncementWindow()
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        ReceiveEnabledCheck.IsChecked = App.Settings.Data.AnnouncementsEnabled;
        KeepRunningCheck.IsChecked = App.Settings.Data.AnnouncementKeepRunning;
        KeepRunningCheck.IsEnabled = ReceiveEnabledCheck.IsChecked == true;
        _initializing = false;

        AnnouncementStore.Changed += OnStoreChanged;
        AnnouncementService.StatusChanged += OnStatusChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            AnnouncementStore.Changed -= OnStoreChanged;
            AnnouncementService.StatusChanged -= OnStatusChanged;
        };

        RefreshList();
        UpdateConnection();
    }

    /// <summary>既に開いていれば前面に出し、なければ新しく開く。</summary>
    public static void Open()
    {
        var app = Application.Current;
        if (app == null || app.Dispatcher.HasShutdownStarted) return;
        var existing = app.Windows.OfType<AnnouncementWindow>().FirstOrDefault();
        if (existing != null)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var owner = app.Windows.OfType<MainWindow>().FirstOrDefault(w => !w.IsStealth && w.IsActive && w.IsLoaded)
            ?? app.Windows.OfType<MainWindow>().FirstOrDefault(w => !w.IsStealth && w.IsLoaded);
        var window = new AnnouncementWindow();
        if (owner != null)
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.Show();
    }

    private void OnStoreChanged()
    {
        if (_closed || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(RefreshList));
    }

    private void OnStatusChanged()
    {
        if (_closed || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(UpdateConnection));
    }

    private void UpdateConnection()
    {
        var status = AnnouncementService.Status;
        ConnectionText.Text = status;
        ConnectionDot.Fill = status == "接続中"
            ? new SolidColorBrush(Color.FromRgb(50, 155, 90))
            : status == "再接続待ち" || status == "接続中..."
                ? new SolidColorBrush(Color.FromRgb(210, 155, 45))
                : new SolidColorBrush(Color.FromRgb(148, 163, 184));
        var all = AnnouncementStore.All();
        CountText.Text = $"{all.Count} 件（未読 {all.Count(x => !x.IsRead)} 件）　接続状態: {status}";
    }

    private void RefreshList()
    {
        if (_closed) return;
        var items = AnnouncementStore.All();
        var rows = items.Select(item => new Row
        {
            Entry = item,
            StateText = item.IsRead ? "既読" : "● 未読",
            Time = FormatTime(item.CreatedAt),
            Severity = item.Severity switch { "critical" => "緊急", "important" => "重要", _ => "通常" },
            Title = item.Title,
        }).ToList();

        var selectedId = (AnnouncementList.SelectedItem as Row)?.Entry.Id;
        _refreshing = true;
        try
        {
            AnnouncementList.ItemsSource = rows;
            if (!string.IsNullOrEmpty(selectedId))
                AnnouncementList.SelectedItem = rows.FirstOrDefault(x => x.Entry.Id == selectedId);
        }
        finally { _refreshing = false; }

        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = $"{items.Count} 件（未読 {items.Count(x => !x.IsRead)} 件）　接続状態: {AnnouncementService.Status}";
        ShowDetail();
    }

    private static string FormatTime(long unixMilliseconds)
    {
        try { return DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds).ToLocalTime().ToString("yyyy/MM/dd HH:mm"); }
        catch { return "日時不明"; }
    }

    private static string CategoryText(string category) => category switch
    {
        "update" => "アップデート",
        "maintenance" => "メンテナンス",
        "development" => "開発情報",
        "security" => "セキュリティ",
        _ => "一般",
    };

    private static string SeverityText(string severity) => severity switch
    {
        "critical" => "緊急",
        "important" => "重要",
        _ => "通常",
    };

    private void ShowDetail()
    {
        if (AnnouncementList.SelectedItem is not Row row)
        {
            DetailTitle.Text = "お知らせを選択してください。";
            DetailMeta.Text = "";
            DetailBody.Text = "";
            DetailUrl.Text = "";
            OpenUrlButton.IsEnabled = false;
            return;
        }

        var item = row.Entry;
        DetailTitle.Text = item.Title;
        DetailMeta.Text = $"{FormatTime(item.CreatedAt)}　／　{CategoryText(item.Category)}　／　{SeverityText(item.Severity)}";
        DetailBody.Text = item.Body;
        DetailUrl.Text = item.Url ?? "";
        OpenUrlButton.IsEnabled = IsHttpUrl(item.Url);
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        if (AnnouncementList.SelectedItem is Row row && !row.Entry.IsRead)
            AnnouncementStore.MarkRead(row.Entry.Id);
        ShowDetail();
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        OpenSelectedUrl();
    }

    private static bool IsHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && string.IsNullOrEmpty(uri.UserInfo);

    private void OpenSelectedUrl()
    {
        if (AnnouncementList.SelectedItem is not Row row || !IsHttpUrl(row.Entry.Url))
        {
            RetroMessage.Show(this, "このお知らせには開ける関連ページがありません。", "NetCompassからのお知らせ");
            return;
        }
        try { Process.Start(new ProcessStartInfo(row.Entry.Url!) { UseShellExecute = true }); }
        catch (Exception ex) { RetroMessage.Show(this, "関連ページを開けませんでした。\n" + ex.Message, "NetCompassからのお知らせ"); }
    }

    private void OpenUrl_Click(object sender, RoutedEventArgs e) => OpenSelectedUrl();

    private void MarkAllRead_Click(object sender, RoutedEventArgs e) => AnnouncementStore.MarkAllRead();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        AsyncHandler.Run(async () =>
        {
            try
            {
                await AnnouncementService.SyncNowAsync();
                await Dispatcher.InvokeAsync(() =>
                    RetroMessage.Show(this, "お知らせを更新しました。", "NetCompassからのお知らせ"));
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                    RetroMessage.Show(this, "お知らせを更新できませんでした。\n" + ex.Message, "NetCompassからのお知らせ"));
            }
        }, "AnnouncementWindow.Refresh");
    }

    private void ReceiveEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool enabled = ReceiveEnabledCheck.IsChecked == true;
        App.Settings.Data.AnnouncementsEnabled = enabled;
        if (!enabled)
        {
            App.Settings.Data.AnnouncementKeepRunning = false;
            KeepRunningCheck.IsChecked = false;
        }
        KeepRunningCheck.IsEnabled = enabled;
        App.Settings.Save();
        WatchAutoStart.Sync();
        AnnouncementService.ApplySettings();
        UpdateConnection();
    }

    private void KeepRunning_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        App.Settings.Data.AnnouncementKeepRunning = KeepRunningCheck.IsChecked == true;
        App.Settings.Save();
        WatchAutoStart.Sync();
    }
}
