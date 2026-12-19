using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NetCompass;

/// <summary>
/// サイトごとの権限・設定の管理画面。左にサイトの一覧、右に選んだサイトの設定を並べる。
/// 変更はその場で保存・反映される（OK ボタンは無い）
/// </summary>
public partial class SiteSettingsWindow : Window
{
    public class SiteRow
    {
        public string Origin { get; set; } = "";
        public string Name { get; set; } = "";
        public string Summary { get; set; } = "";
        public ImageSource? Icon { get; set; }
    }

    private static SiteSettingsWindow? _instance;

    /// <summary>すでに開いていれば前面に出し（select のサイトを選んで）、なければ開く</summary>
    public static void ShowWindow(Window? owner, string? select)
    {
        if (_instance == null)
        {
            _instance = new SiteSettingsWindow(select) { Owner = owner };
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
        {
            if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
            _instance.SelectOrigin(select);
            _instance.Activate();
        }
    }

    private readonly Dictionary<string, ComboBox> _permBoxes = new();
    private ComboBox _popupBox = null!;
    private ComboBox _adBox = null!;
    private TextBox _zoomBox = null!;
    private CheckBox _autoSleepBox = null!;
    private CheckBox _noIndexBox = null!;

    private string? _selected;     // 選んでいるサイト（オリジン）
    private string? _extra;        // まだ設定が無いが、一覧に出しておくサイト（鍵のアイコンから開いたとき）
    private bool _updating;        // 画面の値を入れている間（変更として保存しないため）
    private bool _refreshing;      // 一覧を作り直している間
    private bool _committingZoom;

    public SiteSettingsWindow(string? select = null)
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        _extra = string.IsNullOrEmpty(select) ? null : select;
        _selected = _extra;
        BuildDetailControls();

        SiteStore.Changed += OnStoreChanged;
        Closed += (_, _) => SiteStore.Changed -= OnStoreChanged;

        Refresh();
    }

    // ───────── 右側の入力部品（コードで作る） ─────────

    private static ComboBox MakeCombo(params string[] items)
    {
        var cb = new ComboBox { Width = 190, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var i in items) cb.Items.Add(i);
        cb.SelectedIndex = 0;
        return cb;
    }

    private static Grid MakeRow(string label, FrameworkElement control)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    private static bool? ToBool(int index) => index == 1 ? true : index == 2 ? false : (bool?)null;
    private static int ToIndex(bool? v) => v == null ? 0 : v.Value ? 1 : 2;

    private void BuildDetailControls()
    {
        // 権限: 確認する / 許可 / ブロック
        foreach (var (key, label) in SiteStore.PermissionKinds)
        {
            var k = key;
            var cb = MakeCombo("確認する（既定）", "許可", "ブロック");
            cb.SelectionChanged += (_, _) =>
            {
                if (_updating || _selected == null) return;
                SiteStore.SetPermission(_selected, k, ToBool(cb.SelectedIndex));
            };
            _permBoxes[k] = cb;
            PermPanel.Children.Add(MakeRow(label, cb));
        }

        // ポップアップ
        _popupBox = MakeCombo("環境設定に従う", "許可する", "ブロックする");
        _popupBox.SelectionChanged += (_, _) =>
        {
            if (_updating || _selected == null) return;
            SiteStore.SetPopups(_selected, ToBool(_popupBox.SelectedIndex));
        };
        PagePanel.Children.Add(MakeRow("ポップアップ", _popupBox));

        // 広告ブロック
        _adBox = MakeCombo("環境設定に従う", "ブロックする", "ブロックしない");
        _adBox.SelectionChanged += (_, _) =>
        {
            if (_updating || _selected == null) return;
            SiteStore.SetAds(_selected, ToBool(_adBox.SelectedIndex));
        };
        PagePanel.Children.Add(MakeRow("広告ブロック", _adBox));

        // 拡大率
        _zoomBox = new TextBox { Width = 64, Padding = new Thickness(2, 1, 2, 1) };
        _zoomBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitZoom(); e.Handled = true; } };
        _zoomBox.LostKeyboardFocus += (_, _) => CommitZoom();
        var zoomPanel = new StackPanel { Orientation = Orientation.Horizontal };
        zoomPanel.Children.Add(_zoomBox);
        var zoomHint = new TextBlock
        {
            Text = "%（25〜500。空欄で既定）",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        zoomHint.SetResourceReference(TextBlock.ForegroundProperty, "C_6B7A94");   // テーマに追従
        zoomPanel.Children.Add(zoomHint);
        PagePanel.Children.Add(MakeRow("拡大率", zoomPanel));

        // このサイトだけ自動休止を除外する。手動の休止・復帰操作には影響しない。
        _autoSleepBox = new CheckBox
        {
            Content = "タブを自動休止しない",
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "このサイトのタブは、使っていない状態でも自動休止しません。手動での休止は引き続き利用できます。",
        };
        _autoSleepBox.Click += (_, _) =>
        {
            if (_updating || _selected == null) return;
            SiteStore.SetPreventAutoSleep(_selected, _autoSleepBox.IsChecked == true);
        };
        PagePanel.Children.Add(MakeRow("タブの休止", _autoSleepBox));

        // このサイトのページの本文を、履歴の本文検索用に保存しない。チェックしたとき、すでに保存した分も消す
        _noIndexBox = new CheckBox
        {
            Content = "ページの本文を保存しない",
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "履歴の本文検索用に、このサイトのページの本文を保存しません。チェックすると、保存済みの分も消えます。",
        };
        _noIndexBox.Click += (_, _) =>
        {
            if (_updating || _selected == null) return;
            bool exclude = _noIndexBox.IsChecked == true;
            SiteStore.SetNoTextIndex(_selected, exclude);
            if (exclude) PageIndex.RemoveOrigin(_selected);
        };
        PagePanel.Children.Add(MakeRow("本文検索", _noIndexBox));
    }

    // ───────── 一覧 ─────────

    private static string Summarize(SiteEntry e)
    {
        var parts = new List<string>();
        foreach (var (key, label) in SiteStore.PermissionKinds)
            if (e.Permissions.TryGetValue(key, out var v))
                parts.Add($"{label}: {(v == "Allow" ? "許可" : "ブロック")}");
        if (e.Popups != null) parts.Add("ポップアップ: " + (e.Popups == "Allow" ? "許可" : "ブロック"));
        if (e.Ads != null) parts.Add("広告ブロック: " + (e.Ads == "On" ? "する" : "しない"));
        if (e.Zoom > 0) parts.Add($"拡大率: {(int)Math.Round(e.Zoom * 100)}%");
        if (e.PreventAutoSleep) parts.Add("自動休止しない");
        if (e.NoTextIndex) parts.Add("本文を保存しない");
        return parts.Count == 0 ? "（設定なし）" : string.Join("、", parts);
    }

    private static SiteRow MakeSiteRow(string origin, string summary) => new()
    {
        Origin = origin,
        Name = SiteStore.DisplayName(origin),
        Summary = summary,
        Icon = SiteIcons.Get(origin),
    };

    private void Refresh()
    {
        var q = SearchBox.Text.Trim();
        var entries = SiteStore.All();

        bool zoomOnly = ZoomOnlyCheck.IsChecked == true;   // 拡大率を変えたサイトだけ並べる
        var rows = entries.Where(e => !zoomOnly || e.Zoom > 0).Select(e => MakeSiteRow(e.Origin, Summarize(e))).ToList();
        if (!zoomOnly && _extra != null && !entries.Any(x => string.Equals(x.Origin, _extra, StringComparison.OrdinalIgnoreCase)))
            rows.Add(MakeSiteRow(_extra, "（まだ設定がありません）"));

        rows = rows
            .Where(r => q.Length == 0 || r.Origin.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Origin, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _refreshing = true;
        try
        {
            SiteList.ItemsSource = rows;
            var sel = rows.FirstOrDefault(r => string.Equals(r.Origin, _selected, StringComparison.OrdinalIgnoreCase));
            SiteList.SelectedItem = sel;
            _selected = sel?.Origin;
        }
        finally { _refreshing = false; }

        EmptyText.Visibility = rows.Count == 0 && q.Length == 0 && !zoomOnly ? Visibility.Visible : Visibility.Collapsed;
        int zoomed = entries.Count(x => x.Zoom > 0);
        CountText.Text = zoomOnly ? $"拡大率を変えたサイト: {zoomed} 件" : $"{entries.Count} サイト（拡大率を変えたサイト: {zoomed} 件）";
        ShowDetail();
    }

    private void SelectOrigin(string? origin)
    {
        if (string.IsNullOrEmpty(origin)) return;
        _extra = origin;
        _selected = origin;
        SearchBox.Text = "";        // 検索で隠れないように（TextChanged で Refresh される）
        Refresh();
    }

    private void OnStoreChanged() => Refresh();

    private void ShowDetail()
    {
        bool has = _selected != null;
        DetailScroll.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        HintText.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        DeleteBtn.IsEnabled = has && SiteStore.Get(_selected!) != null;
        if (has) LoadDetail(_selected!);
    }

    private void LoadDetail(string origin)
    {
        _updating = true;
        try
        {
            SiteTitle.Text = SiteStore.DisplayName(origin);
            SiteSub.Text = origin;
            SiteIconImg.Source = SiteIcons.Get(origin) ?? (ImageSource?)TryFindResource("IconGlobe");

            foreach (var (key, _) in SiteStore.PermissionKinds)
                _permBoxes[key].SelectedIndex = ToIndex(SiteStore.GetPermission(origin, key));

            _popupBox.SelectedIndex = ToIndex(SiteStore.PopupsAllowed(origin));
            _adBox.SelectedIndex = ToIndex(SiteStore.AdsEnabled(origin));

            var z = SiteStore.GetZoom(origin);
            _zoomBox.Text = z == null ? "" : ((int)Math.Round(z.Value * 100)).ToString();
            _autoSleepBox.IsChecked = SiteStore.PreventsAutoSleep(origin);
            _noIndexBox.IsChecked = SiteStore.TextIndexExcluded(origin);
        }
        finally { _updating = false; }
    }

    // ───────── 操作 ─────────

    private void Search_Changed(object s, TextChangedEventArgs e)
    {
        if (SiteList == null) return;   // 初期化中
        Refresh();
    }

    private void SiteList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        _selected = (SiteList.SelectedItem as SiteRow)?.Origin;
        CookieText.Text = "";
        ShowDetail();
    }

    private void CommitZoom()
    {
        if (_updating || _committingZoom || _selected == null) return;
        _committingZoom = true;
        try
        {
            var text = _zoomBox.Text.Trim().TrimEnd('%', '％').Trim();
            double? factor;
            if (text.Length == 0) factor = null;
            else if (int.TryParse(text, out var pct) && pct >= 25 && pct <= 500) factor = pct / 100.0;
            else
            {
                LoadDetail(_selected);
                RetroMessage.Show(this, "拡大率は 25〜500 の数字で入力してください。\n（空欄にすると既定に戻ります）", Title);
                return;
            }

            // 変わっていないときは保存し直さない
            double? current = SiteStore.GetZoom(_selected);
            bool same = (current == null && factor == null)
                     || (current != null && factor != null && Math.Abs(current.Value - factor.Value) < 0.0001);
            if (same) return;

            SiteStore.SetZoom(_selected, factor);
            MainWindow.ApplySiteZoomToTabs(_selected);   // 開いているタブにも、すぐ反映する
        }
        finally { _committingZoom = false; }
    }

    private void DeleteCookies_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        if (_selected == null || !Uri.TryCreate(_selected, UriKind.Absolute, out var u) || u.Scheme == "file") return;
        var core = MainWindow.FindNormalCore();
        if (core == null)
        {
            RetroMessage.Show(this, "Cookie を削除するには、通常のウィンドウでページを開いておく必要があります。", Title);
            return;
        }
        string host = u.Host.ToLowerInvariant();
        if (!RetroMessage.Show(this,
                $"「{host}」が保存した Cookie を削除します。\nログイン状態などが消えます。よろしいですか？", Title, confirm: true))
            return;

        try
        {
            var all = await core.CookieManager.GetCookiesAsync("");
            int n = 0;
            foreach (var c in all)
            {
                var d = c.Domain.TrimStart('.').ToLowerInvariant();
                if (d.Length == 0) continue;
                if (host == d || host.EndsWith("." + d) || d.EndsWith("." + host))
                {
                    core.CookieManager.DeleteCookie(c);
                    n++;
                }
            }
            CookieText.Text = n == 0 ? "削除する Cookie はありませんでした" : $"{n} 件の Cookie を削除しました";
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "Cookie を削除できませんでした。\n" + ex.Message, Title);
        }
    }, "SiteSettingsWindow.DeleteCookies_Click");

    private void DeleteSite_Click(object s, RoutedEventArgs e)
    {
        if (_selected == null) return;
        var origin = _selected;
        if (!RetroMessage.Show(this, $"「{SiteStore.DisplayName(origin)}」の権限・設定をすべて削除しますか？", Title, confirm: true)) return;
        if (string.Equals(_extra, origin, StringComparison.OrdinalIgnoreCase)) _extra = null;
        SiteStore.Remove(origin);
        MainWindow.ApplySiteZoomToTabs(origin);
        Refresh();
    }

    private void ZoomOnly_Click(object s, RoutedEventArgs e) => Refresh();

    private void ResetAllZoom_Click(object s, RoutedEventArgs e)
    {
        int zoomed = SiteStore.All().Count(x => x.Zoom > 0);
        if (zoomed == 0) { RetroMessage.Show(this, "拡大率を変えているサイトはありません。", Title); return; }
        if (!RetroMessage.Show(this, $"拡大率を変えている {zoomed} サイトを、すべて既定の拡大率に戻しますか？\n（許可・ポップアップ・広告ブロックの設定は残ります）", Title, confirm: true)) return;
        SiteStore.ClearAllZoom();
        MainWindow.ApplySiteZoomToTabs(null);   // 開いているタブにも、すぐ反映する
        Refresh();
    }

    private void DeleteAll_Click(object s, RoutedEventArgs e)
    {
        if (SiteStore.All().Count == 0) return;
        if (!RetroMessage.Show(this, "すべてのサイトの権限・設定を削除しますか？", Title, confirm: true)) return;
        _extra = null;
        _selected = null;
        SiteStore.ClearAll();
        MainWindow.ApplySiteZoomToTabs(null);
        Refresh();
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
