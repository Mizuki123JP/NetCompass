using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Globalization;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>ウォッチの一覧（ツール → ウォッチの一覧）。確認・MiniView で表示・変更履歴の表示・名前や間隔の変更・一時停止・削除ができる</summary>
public partial class WatchWindow : Window
{
    public class Row
    {
        public string Id { get; set; } = "";
        public string Mark { get; set; } = "";
        public string Label { get; set; } = "";
        public string Value { get; set; } = "";
        public string State { get; set; } = "";
        public string Interval { get; set; } = "";
        public string Condition { get; set; } = "";
        public string Checked { get; set; } = "";
        public string Changed { get; set; } = "";
        public string Page { get; set; } = "";
        public string Url { get; set; } = "";
        public bool Unread { get; set; }
        public bool Enabled { get; set; }
        public long SnoozeUntil { get; set; }
    }

    private readonly Action<string> _openPage;
    private readonly Action<string> _openMini;
    private DispatcherTimer? _snoozeTimer;
    private bool _refreshing;
    private bool _quietError;        // おやすみ時間のエラー表示中（二重に出さない）
    private string _notice = "";     // 操作の結果の文。一覧を更新しても、少しの間は残す
    private long _noticeUntil;

    /// <param name="openPage">ページを開く（URL を受け取る）</param>
    /// <param name="openMini">MiniView に「ウォッチ専用の小窓」として出す（項目の Id を受け取る）</param>
    public WatchWindow(Action<string> openPage, Action<string> openMini)
    {
        _openPage = openPage;
        _openMini = openMini;
        InitializeComponent(); WindowSizeMemory.Attach(this);
        IntervalBox.Items.Add(new ComboBoxItem { Content = "（変更しない）", Tag = 0 });
        foreach (var (m, t) in WatchAddWindow.Intervals) IntervalBox.Items.Add(new ComboBoxItem { Content = t, Tag = m });
        IntervalBox.SelectedIndex = 0;
        EnabledCheck.IsChecked = App.Settings.Data.WatchEnabled;
        NotifyCheck.IsChecked = App.Settings.Data.WatchNotify;
        SoundCheck.IsChecked = App.Settings.Data.WatchSound;
        KeepCheck.IsChecked = App.Settings.Data.WatchKeepRunning;
        AutoCheck.IsChecked = App.Settings.Data.WatchAutoStart;
        QuietCheck.IsChecked = App.Settings.Data.WatchQuietHoursEnabled;
        QuietStartBox.Text = App.Settings.Data.WatchQuietStart;
        QuietEndBox.Text = App.Settings.Data.WatchQuietEnd;
        Refresh();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
        SearchBox.PreviewKeyDown += (_, e) =>
        {
            // 文字があるときの Esc は、ウィンドウを閉じずに検索を消す
            if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; }
            else if (e.Key == Key.Down && WatchList.Items.Count > 0)
            {
                if (WatchList.SelectedIndex < 0) WatchList.SelectedIndex = 0;
                WatchList.ScrollIntoView(WatchList.SelectedItem);
                WatchList.UpdateLayout();
                (WatchList.ItemContainerGenerator.ContainerFromItem(WatchList.SelectedItem) as UIElement)?.Focus();
                e.Handled = true;
            }
        };
        WatchList.PreviewMouseRightButtonUp += ShowRowMenu;
        WatchStore.Changed += OnStoreChanged;
        // 入力欄にいるまま閉じても、正しい時刻なら保存する
        Closing += (_, _) => SaveQuietHours(showError: false);
        Closed += (_, _) => { WatchStore.Changed -= OnStoreChanged; _snoozeTimer?.Stop(); };
    }

    private void OnStoreChanged() => Dispatcher.BeginInvoke(new Action(Refresh));

    internal static string FormatTime(long ms)
    {
        try
        {
            if (ms <= 0 || ms > 253_402_300_799_000) return "";
            var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
            return t.Date == DateTime.Today ? t.ToString("HH:mm:ss") : t.ToString("MM/dd HH:mm");
        }
        catch (Exception ex) { Program.LogIgnored("WatchWindow.FormatTime", ex); return ""; }
    }

    internal static string OneLine(string? s)
    {
        var t = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length > 120 ? t.Substring(0, 120) + "…" : t;
    }

    private static string StateText(WatchItem w)
    {
        if (!w.Enabled) return "一時停止中";
        if (w.SnoozeUntil > WatchStore.Now()) return "通知スヌーズ中";
        return w.Status switch
        {
            "ok" => "監視中",
            "notfound" => w.FailCount >= 3 ? "場所が見つからない" : "確認中（再試行）",
            "error" => "読み込めない",
            _ => "確認待ち",
        };
    }

    private void Refresh()
    {
        if (WatchList == null) return;
        _refreshing = true;
        try
        {
            var selected = WatchList.SelectedItems.OfType<Row>().Select(r => r.Id).ToHashSet();
            var all = WatchStore.All().ToList();
            var terms = SearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var rows = all
                .Where(w => terms.All(t => Matches(w, t)))
                .Select(w => new Row
                {
                    Id = w.Id,
                    Mark = w.Unread ? "●" : "",
                    Label = w.Label,
                    Value = w.LastText == null ? "(まだ確認できていません)" : (w.LastText.Length == 0 ? "(空)" : OneLine(w.LastText)),
                    State = StateText(w),
                    Interval = WatchAddWindow.FormatInterval(w.IntervalMinutes),
                    Condition = WatchCondition.Describe(w.Condition, w.ConditionValue, w.ConditionValue2),
                    Checked = FormatTime(w.LastChecked),
                    Changed = FormatTime(w.LastChanged),
                    Page = UrlHelper.ToDisplay(w.Url) + (WatchStore.IsPageSelector(w.Selector) ? "（ページ全体）" : ""),
                    Url = w.Url,
                    Unread = w.Unread,
                    Enabled = w.Enabled,
                    SnoozeUntil = w.SnoozeUntil,
                })
                .ToList();
            WatchList.ItemsSource = rows;
            foreach (var r in rows) if (selected.Contains(r.Id)) WatchList.SelectedItems.Add(r);
            ScheduleSnoozeRefresh(all.Select(w => w.SnoozeUntil));
            int unread = all.Count(w => w.Unread);
            CountText.Text = (terms.Length > 0 ? $"{all.Count} 件中 {rows.Count} 件を表示" : $"{all.Count} 件") + (unread > 0 ? $"（未確認の変化 {unread} 件 ●）" : "") + (WatchService.IsBusy ? "　確認中…" : "")
                + (Environment.TickCount64 < _noticeUntil ? "　" + _notice : "");
        }
        finally { _refreshing = false; }
    }

    private static bool Matches(WatchItem w, string term)
    {
        bool C(string? s) => s != null && s.Contains(term, StringComparison.OrdinalIgnoreCase);
        return C(w.Label) || C(w.LastText) || C(w.Url) || C(UrlHelper.ToDisplay(w.Url));
    }

    private void Search_Changed(object s, TextChangedEventArgs e) => Refresh();

    private void Settings_Click(object s, RoutedEventArgs e)
    {
        bool open = SettingsPanel.Visibility != Visibility.Visible;
        SettingsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SettingsBtn.Content = open ? "設定(_G) ▲" : "設定(_G) ▼";
    }

    private void ScheduleSnoozeRefresh(IEnumerable<long> deadlines)
    {
        _snoozeTimer?.Stop();
        long now = WatchStore.Now();
        long next = deadlines.Where(x => x > now).DefaultIfEmpty(0).Min();
        if (next <= 0) return;
        _snoozeTimer ??= new DispatcherTimer();
        _snoozeTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(next - now, 100, int.MaxValue));
        _snoozeTimer.Tick -= SnoozeTimer_Tick;
        _snoozeTimer.Tick += SnoozeTimer_Tick;
        _snoozeTimer.Start();
    }

    private void SnoozeTimer_Tick(object? sender, EventArgs e)
    {
        _snoozeTimer?.Stop();
        Refresh();
    }

    private List<Row> Selected() => WatchList.SelectedItems.OfType<Row>().ToList();

    private void ShowNotice(string text)
    {
        _notice = text;
        _noticeUntil = Environment.TickCount64 + 5000;
        CountText.Text = text;
    }

    private void List_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        // 1件にしか使えないボタンは、複数選んでいる間は押せなくする（右クリックメニューと同じ）
        OpenBtn.IsEnabled = EditBtn.IsEnabled = WatchList.SelectedItems.Count <= 1;
        if (_refreshing) return;
        // 選ぶと「変化に気づいた」ことにして、● を消す
        var ids = Selected().Where(r => r.Unread).Select(r => r.Id).ToList();
        foreach (var id in ids) WatchStore.Update(id, w => w.Unread = false);
    }

    private void List_DoubleClick(object s, MouseButtonEventArgs e)
    {
        if (WatchList.SelectedItem is Row r) _openMini(r.Id);
    }

    private void Enabled_Click(object s, RoutedEventArgs e)
    {
        App.Settings.Data.WatchEnabled = EnabledCheck.IsChecked == true;
        App.Settings.Save();
    }

    private void Notify_Click(object s, RoutedEventArgs e)
    {
        App.Settings.Data.WatchNotify = NotifyCheck.IsChecked == true;
        App.Settings.Save();
    }

    private void Sound_Click(object s, RoutedEventArgs e)
    {
        App.Settings.Data.WatchSound = SoundCheck.IsChecked == true;
        App.Settings.Save();
        if (SoundCheck.IsChecked == true) WatchSound.Play();   // 試しに1回鳴らす
    }

    private void Keep_Click(object s, RoutedEventArgs e)
    {
        App.Settings.Data.WatchKeepRunning = KeepCheck.IsChecked == true;
        App.Settings.Save();
    }

    private void Auto_Click(object s, RoutedEventArgs e)
    {
        bool on = AutoCheck.IsChecked == true;
        bool backgroundEnabled = on || (App.Settings.Data.AnnouncementsEnabled && App.Settings.Data.AnnouncementKeepRunning);
        if (!WatchAutoStart.Apply(backgroundEnabled))
        {
            AutoCheck.IsChecked = !on;   // 登録できなかったので、元に戻す
            RetroMessage.Show(this, "Windows の自動起動の設定を変更できませんでした。", "ウォッチ");
            return;
        }
        App.Settings.Data.WatchAutoStart = on;
        App.Settings.Save();
    }

    private static bool TryClock(string text, out string normalized)
    {
        text = (text ?? "").Trim();
        if (TimeSpan.TryParseExact(text, @"hh\:mm", CultureInfo.InvariantCulture, out var value)
            && value >= TimeSpan.Zero && value < TimeSpan.FromDays(1))
        {
            normalized = value.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            return true;
        }
        normalized = "";
        return false;
    }

    private bool SaveQuietHours(bool showError)
    {
        if (!TryClock(QuietStartBox.Text, out var start) || !TryClock(QuietEndBox.Text, out var end) || start == end)
        {
            if (showError)
            {
                _quietError = true;
                try { RetroMessage.Show(this, "開始と終了は HH:mm（00:00〜23:59）で入力し、同じ時刻は指定しないでください。", "ウォッチのおやすみ時間"); }
                finally { _quietError = false; }
            }
            return false;
        }
        QuietStartBox.Text = start;
        QuietEndBox.Text = end;
        var cfg = App.Settings.Data;
        cfg.WatchQuietStart = start;
        cfg.WatchQuietEnd = end;
        cfg.WatchQuietHoursEnabled = QuietCheck.IsChecked == true;
        App.Settings.Save();
        return true;
    }

    private void Quiet_Click(object s, RoutedEventArgs e)
    {
        if (!SaveQuietHours(showError: QuietCheck.IsChecked == true))
            QuietCheck.IsChecked = App.Settings.Data.WatchQuietHoursEnabled;
    }

    private void QuietTime_LostKeyboardFocus(object s, KeyboardFocusChangedEventArgs e)
    {
        // 開始と終了の間を移るときは、まだ確かめない（両方を直してから確かめる）
        if (_quietError || e.NewFocus == QuietStartBox || e.NewFocus == QuietEndBox) return;
        if (!SaveQuietHours(showError: true))
        {
            QuietStartBox.Text = App.Settings.Data.WatchQuietStart;
            QuietEndBox.Text = App.Settings.Data.WatchQuietEnd;
        }
    }

    private void QuietTime_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (SaveQuietHours(showError: true)) Keyboard.ClearFocus();
        e.Handled = true;
    }

    /// <summary>下の「その他」ボタン：ときどき使う操作をまとめて出す</summary>
    private void More_Click(object s, RoutedEventArgs e)
    {
        var rows = Selected();
        var cm = new ContextMenu { Style = (Style)FindResource("NcContextMenu") };
        MenuItem Add(string header, RoutedEventHandler? click, bool enabled)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (click != null) mi.Click += click;
            cm.Items.Add(mi);
            return mi;
        }
        bool one = rows.Count == 1;
        bool any = rows.Count > 0;
        Add("MiniViewで見る(_I)", Mini_Click, one);
        Add("変更履歴(_H)...", History_Click, one);
        AddSnoozeItems(Add("通知をスヌーズ(_S)", null, any), rows);
        Add("一時停止/再開(_P)", Toggle_Click, any);
        cm.Items.Add(new Separator());
        Add("通知履歴(_N)...", NotifyLog_Click, true);
        Add("通知先(_T)...", NotifySettings_Click, true);
        cm.PlacementTarget = s as UIElement;
        cm.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        cm.IsOpen = true;
    }

    /// <summary>スヌーズの選択肢を足す（下の「その他」と、右クリックメニューで共通）</summary>
    private void AddSnoozeItems(ItemsControl menu, List<Row> rows)
    {
        foreach (var (minutes, label) in new[] { (30, "30分"), (60, "1時間"), (180, "3時間") })
        {
            int duration = minutes;
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) =>
            {
                long until = WatchStore.Now() + duration * 60_000L;
                foreach (var r in rows) WatchStore.Update(r.Id, w => w.SnoozeUntil = until);
                ShowNotice($"選んだ {rows.Count} 件の通知を {label} スヌーズしました（確認は続きます）");
            };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var cancel = new MenuItem { Header = "スヌーズを解除" };
        cancel.Click += (_, _) =>
        {
            foreach (var r in rows) WatchStore.Update(r.Id, w => w.SnoozeUntil = 0);
            ShowNotice($"選んだ {rows.Count} 件のスヌーズを解除しました");
        };
        menu.Items.Add(cancel);
    }

    /// <summary>行の右クリック：よく使う操作を出す（選んでいない行なら、その行だけを選び直す）</summary>
    private void ShowRowMenu(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source
            || ItemsControl.ContainerFromElement(WatchList, source) is not ListViewItem { DataContext: Row row } item) return;
        if (!item.IsSelected) { WatchList.SelectedItems.Clear(); item.IsSelected = true; }
        var rows = Selected();
        var cm = new ContextMenu { Style = (Style)FindResource("NcContextMenu") };
        MenuItem Add(string header, RoutedEventHandler? click, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (click != null) mi.Click += click;
            cm.Items.Add(mi);
            return mi;
        }
        bool one = rows.Count == 1;
        Add("今すぐ確認(_C)", CheckNow_Click);
        Add("MiniViewで見る(_I)", Mini_Click, one);
        Add("ページを開く(_O)", Open_Click, one);
        Add("変更履歴(_H)...", History_Click, one);
        Add("名前・間隔・条件(_E)...", Edit_Click, one);
        cm.Items.Add(new Separator());
        AddSnoozeItems(Add("通知をスヌーズ(_S)", null), rows);
        Add("一時停止/再開(_P)", Toggle_Click);
        cm.Items.Add(new Separator());
        Add("削除(_D)", Delete_Click);
        cm.IsOpen = true;
        e.Handled = true;
    }

    private void Interval_Changed(object s, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || IntervalBox.SelectedItem is not ComboBoxItem { Tag: int m } || m <= 0) return;
        foreach (var r in Selected()) WatchStore.Update(r.Id, w => w.IntervalMinutes = m);
        IntervalBox.SelectedIndex = 0;   // 次の選択に備えて「変更しない」に戻す
    }

    private void CheckNow_Click(object s, RoutedEventArgs e)
    {
        var rows = Selected();
        if (rows.Count == 0) rows = WatchList.Items.OfType<Row>().ToList();   // 何も選んでいなければ、すべて
        if (rows.Count == 0) return;
        int skipped = WatchService.CheckNow(rows.Select(r => r.Id));
        int started = rows.Count - skipped;
        ShowNotice(started > 0
            ? $"{started} 件の確認を始めました。終わると一覧が更新されます" + (skipped > 0 ? $"（MiniView で開いている {skipped} 件は、小窓が確認中のため除きました）" : "")
            : $"MiniView で開いている {skipped} 件は、小窓が確認中のため、ここでは確認しません");
    }

    private void Mini_Click(object s, RoutedEventArgs e)
    {
        if (WatchList.SelectedItem is Row r) _openMini(r.Id);
        else RetroMessage.Show(this, "MiniView で見る項目を、一覧から選んでください。", "ウォッチ");
    }

    private void Open_Click(object s, RoutedEventArgs e)
    {
        if (WatchList.SelectedItem is Row r) _openPage(r.Url);
        else RetroMessage.Show(this, "開く項目を、一覧から選んでください。", "ウォッチ");
    }

    private void History_Click(object s, RoutedEventArgs e)
    {
        var rows = Selected();
        if (rows.Count != 1) { RetroMessage.Show(this, "変更履歴を見る項目を、一覧から1件選んでください。", "ウォッチ"); return; }
        if (WatchStore.Get(rows[0].Id) == null) return;
        SubWindow.Open(new WatchHistoryWindow(rows[0].Id) { Owner = this });
    }

    private void NotifyLog_Click(object s, RoutedEventArgs e) => SubWindow.Open(new WatchNotifyLogWindow { Owner = this });

    private void NotifySettings_Click(object s, RoutedEventArgs e) => SubWindow.Open(new WatchNotifySettingsWindow { Owner = this });

    private void Edit_Click(object s, RoutedEventArgs e)
    {
        if (WatchList.SelectedItem is not Row r) { RetroMessage.Show(this, "変更する項目を、一覧から選んでください。", "ウォッチ"); return; }
        var w = WatchStore.Get(r.Id);
        if (w == null) return;
        var dlg = new WatchAddWindow("名前・確認間隔・条件の変更", UrlHelper.ToDisplay(w.Url), w.Label, w.IntervalMinutes, w.LastText,
            WatchStore.IsPageSelector(w.Selector), w.Condition, w.ConditionValue, w.ConditionValue2) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        WatchStore.Update(w.Id, x => { x.Label = dlg.ResultLabel; x.IntervalMinutes = dlg.ResultInterval; x.Condition = dlg.ResultCondition; x.ConditionValue = dlg.ResultConditionValue; x.ConditionValue2 = dlg.ResultConditionValue2; });
    }

    private void Toggle_Click(object s, RoutedEventArgs e)
    {
        var rows = Selected();
        // 1件でも動いていれば全部を一時停止、すべて止まっていれば全部を再開（混ざっていても入れ替わらない）
        bool enable = !rows.Any(r => r.Enabled);
        foreach (var r in rows) WatchStore.Update(r.Id, w => w.Enabled = enable);
    }

    private void Delete_Click(object s, RoutedEventArgs e)
    {
        var rows = Selected();
        if (rows.Count == 0) { RetroMessage.Show(this, "削除する項目を、一覧から選んでください。", "ウォッチ"); return; }
        var msg = rows.Count == 1 ? $"「{rows[0].Label}」のウォッチを削除しますか？" : $"選んだ {rows.Count} 件のウォッチを削除しますか？";
        if (!RetroMessage.Show(this, msg, "ウォッチ", true)) return;
        foreach (var r in rows) WatchStore.Remove(r.Id);
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
