using System.Windows;

namespace NetCompass;

public partial class SettingsWindow : Window
{
    private static readonly int[] RowChoices = { 2, 3, 4, 5, 6, 7, 8, 9, 10 };
    private static readonly int[] WidthChoices = { 80, 100, 120, 140, 150, 160, 180, 200, 250, 300 };
    private static readonly int[] MinWidthChoices = { 60, 70, 80, 100, 120, 140, 160, 200 };
    private static readonly int[] SleepChoices = { 5, 10, 15, 30, 60, 120, 240 };   // 休止するまでの分数
    // パスワードマネージャーを自動で閉じるまでの時間（分。0 は閉じない）
    private static readonly (string Label, int Minutes)[] PwIdleChoices =
        { ("1分", 1), ("3分", 3), ("5分", 5), ("10分", 10), ("15分", 15), ("30分", 30), ("閉じない", 0) };

    /// <summary>候補の ComboBox に並べ、いまの値を選ぶ（候補に無い値は、その値を追加して選ぶ）</summary>
    private static void FillNumbers(System.Windows.Controls.ComboBox box, int[] choices, int current)
    {
        var list = choices.ToList();
        if (!list.Contains(current)) { list.Add(current); list.Sort(); }
        box.Items.Clear();
        foreach (var n in list) box.Items.Add(n);
        box.SelectedItem = current;
    }

    // 表示名と保存する値の組
    private static readonly (string Label, string Value)[] NewTabPosChoices =
        { ("末尾", "End"), ("現在のタブの右隣", "Next") };
    private static readonly (string Label, string Value)[] SchemeChoices =
        { ("ブラウザー（Windows）に合わせる", "Auto"), ("ライト", "Light"), ("ダーク", "Dark") };
    private static readonly (string Label, string Value)[] TrackChoices =
        { ("オフ", "None"), ("基本", "Basic"), ("バランス（標準）", "Balanced"), ("厳格", "Strict") };
    private static readonly (string Label, string Value)[] AutoplayChoices =
        { ("標準", "Default"), ("ユーザーの操作が必要", "UserGesture"), ("常に許可", "Allow") };
    private static readonly int[] FastConnChoices = { 2, 4, 8, 16 };
    private static readonly int[] ZoomChoices = { 50, 75, 90, 100, 110, 125, 150, 175, 200, 300 };

    private static void FillChoices(System.Windows.Controls.ComboBox box, (string Label, string Value)[] choices, string current)
    {
        box.Items.Clear();
        foreach (var c in choices) box.Items.Add(c.Label);
        int i = Array.FindIndex(choices, c => c.Value == current);
        box.SelectedIndex = i < 0 ? 0 : i;
    }

    private static string PickedValue(System.Windows.Controls.ComboBox box, (string Label, string Value)[] choices)
        => box.SelectedIndex >= 0 && box.SelectedIndex < choices.Length ? choices[box.SelectedIndex].Value : choices[0].Value;

    private List<(string Label, int Minutes)> PwIdleList = new();

    private static int Picked(System.Windows.Controls.ComboBox box, int fallback)
        => box.SelectedItem is int n ? n : fallback;

    public SettingsWindow()
    {
        InitializeComponent();
        // 前に見ていたカテゴリから開く
        InitCategories();
        Closing += (_, _) =>
        {
            SaveBounds();
            if (CategoryList.SelectedIndex >= 0) App.Settings.Data.SettingsCategory = CategoryList.SelectedIndex;
            App.Settings.Save();
        };
        RestoreBoundsFromSettings();
        LoadAllCategories(App.Settings.Data);
        _shown = Snapshot(App.Settings.Data);
        HookReaderPreview();
    }

    // ───────── リーダーモード ─────────

    private static readonly (string Label, string Value)[] ReaderThemeChoices =
        ReaderScript.Themes.Select(t => (t.Label, t.Key)).ToArray();
    private static readonly (string Label, string Value)[] ReaderFontChoices =
        ReaderScript.Fonts.Select(f => (f.Label, f.Key)).ToArray();
    private static readonly (string Label, string Value)[] ReaderAlignChoices =
        ReaderScript.Aligns.Select(a => (a.Label, a.Key)).ToArray();
    private static readonly (string Label, string Value)[] ReaderParaChoices =
        { ("なし", "0"), ("狭い", "50"), ("標準（1文字分）", "100"), ("広い", "150"), ("とても広い", "200"), ("最大", "300") };
    private static readonly int[] ReaderSizeChoices = { 12, 14, 15, 16, 17, 18, 19, 20, 22, 24, 26, 28, 32, 36, 40 };
    private static readonly int[] ReaderLhChoices = { 120, 140, 150, 160, 170, 180, 190, 200, 220, 240, 260 };
    private static readonly int[] ReaderWidthChoices = { 20, 24, 28, 30, 32, 34, 36, 38, 40, 45, 50, 60, 70, 80 };
    private static readonly int[] ReaderRateChoices = { 50, 75, 90, 100, 110, 125, 150, 175, 200 };

    private void LoadReader(SettingsData d)
    {
        foreach (System.Windows.Controls.ComboBox b in new[] { ReaderThemeBox, ReaderFontBox, ReaderAlignBox, ReaderParaBox, ReaderSizeBox, ReaderLhBox, ReaderWidthBox, ReaderRateBox })
            b.Items.Clear();
        FillChoices(ReaderThemeBox, ReaderThemeChoices, d.ReaderTheme);
        FillChoices(ReaderFontBox, ReaderFontChoices, d.ReaderFont);
        FillChoices(ReaderAlignBox, ReaderAlignChoices, d.ReaderAlign);
        var para = ReaderParaChoices.OrderBy(c => Math.Abs(int.Parse(c.Value) - d.ReaderParagraphSpacing)).First().Value;
        FillChoices(ReaderParaBox, ReaderParaChoices, para);
        FillNumbers(ReaderSizeBox, ReaderSizeChoices, d.ReaderFontSize);
        FillNumbers(ReaderLhBox, ReaderLhChoices, d.ReaderLineHeight);
        FillNumbers(ReaderWidthBox, ReaderWidthChoices, d.ReaderWidth);
        FillNumbers(ReaderRateBox, ReaderRateChoices, d.ReaderSpeechRate);
        ReaderBgBox.Text = d.ReaderBg;
        ReaderFgBox.Text = d.ReaderFg;
        if (ReaderCustomFontBox.Items.Count == 0)
        {
            try
            {
                var ja = System.Windows.Markup.XmlLanguage.GetLanguage("ja-jp");
                var names = System.Windows.Media.Fonts.SystemFontFamilies
                    .Select(f => f.FamilyNames.TryGetValue(ja, out var n) ? n : f.Source)
                    .Distinct().OrderBy(n => n, StringComparer.CurrentCulture);
                foreach (var n in names) ReaderCustomFontBox.Items.Add(n);
            }
            catch (Exception ignoredEx1) { Program.LogIgnored("SettingsWindow.LoadReader", ignoredEx1); }
        }
        ReaderCustomFontBox.Text = d.ReaderCustomFont;
        ReaderIndentCheck.IsChecked = d.ReaderIndent;
        ReaderVerticalCheck.IsChecked = d.ReaderVertical;
        ReaderImagesCheck.IsChecked = d.ReaderShowImages;
        ReaderLinksCheck.IsChecked = d.ReaderShowLinks;
        ReaderMetaCheck.IsChecked = d.ReaderShowMeta;
        ReaderButtonCheck.IsChecked = d.ReaderShowButton;
        ReaderAutoBox.Text = string.Join(Environment.NewLine, d.ReaderAutoHosts);
        UpdateReaderPreview();
    }

    private void HookReaderPreview()
    {
        foreach (System.Windows.Controls.ComboBox b in new[] { ReaderThemeBox, ReaderFontBox, ReaderAlignBox, ReaderParaBox, ReaderSizeBox, ReaderLhBox, ReaderWidthBox })
            b.SelectionChanged += (_, _) => UpdateReaderPreview();
        ReaderPreview.SizeChanged += (_, e) => { if (e.WidthChanged) UpdateReaderPreview(); };   // 幅が決まったら、収まるように作り直す
        ReaderBgBox.TextChanged += (_, _) => UpdateReaderPreview();
        ReaderFgBox.TextChanged += (_, _) => UpdateReaderPreview();
        ReaderCustomFontBox.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(new Action(UpdateReaderPreview));
        ReaderCustomFontBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new System.Windows.Controls.TextChangedEventHandler((_, _) => UpdateReaderPreview()));
        foreach (System.Windows.Controls.CheckBox c in new[] { ReaderIndentCheck, ReaderMetaCheck, ReaderVerticalCheck })
        {
            c.Checked += (_, _) => UpdateReaderPreview();
            c.Unchecked += (_, _) => UpdateReaderPreview();
        }
    }

    private static System.Windows.Media.SolidColorBrush BrushOf(string hex)
    {
        try { return new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)); }
        catch (Exception ignoredEx2) { Program.LogIgnored("SettingsWindow.BrushOf", ignoredEx2); return System.Windows.Media.Brushes.Transparent; }
    }

    private const string PreviewBody = "吾輩は猫である。名前はまだ無い。どこで生れたかとんと見当がつかぬ。何でも薄暗いじめじめした所でニャーニャー泣いていた事だけは記憶している。吾輩はここで始めて人間というものを見た。";

    private void UpdateReaderPreview()
    {
        if (ReaderPreview == null || ReaderThemeBox.SelectedIndex < 0) return;
        var theme = PickedValue(ReaderThemeBox, ReaderThemeChoices);
        var font = PickedValue(ReaderFontBox, ReaderFontChoices);
        bool custom = theme == "Custom";
        ReaderCustomColors.IsEnabled = custom;
        ReaderCustomFontRow.IsEnabled = font == "Custom";
        var pal = ReaderScript.Palette(theme, ReaderBgBox.Text, ReaderFgBox.Text);
        ReaderBgSwatch.Background = ReaderScript.IsHex(ReaderBgBox.Text) ? BrushOf(ReaderBgBox.Text.Trim()) : null;
        ReaderFgSwatch.Background = ReaderScript.IsHex(ReaderFgBox.Text) ? BrushOf(ReaderFgBox.Text.Trim()) : null;

        ReaderPreview.Background = BrushOf(pal[0]);
        ReaderPreviewTitle.Foreground = ReaderPreviewBody.Foreground = BrushOf(pal[1]);
        ReaderPreviewMeta.Foreground = BrushOf(pal[3]);
        ReaderPreviewMeta.Visibility = ReaderMetaCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        var customName = ReaderCustomFontBox.Text ?? "";
        var family = new System.Windows.Media.FontFamily(ReaderScript.FontWpf(font, customName));
        double size = Picked(ReaderSizeBox, 18);
        double lh = Picked(ReaderLhBox, 180) / 100.0;
        int width = Picked(ReaderWidthBox, 38);
        ReaderPreviewTitle.FontFamily = ReaderPreviewBody.FontFamily = family;
        ReaderPreviewTitle.FontSize = size * 1.4;
        ReaderPreviewBody.FontSize = size;
        ReaderPreviewBody.LineHeight = size * lh;
        ReaderPreviewBody.TextAlignment = PickedValue(ReaderAlignBox, ReaderAlignChoices) == "Left" ? TextAlignment.Left : TextAlignment.Justify;
        ReaderPreviewBody.Text = (ReaderIndentCheck.IsChecked == true ? "　" : "") + PreviewBody;
        // 本文の幅は「文字の大きさ × 1行の文字数」。プレビューの枠より広いときは枠に収めて、左右が見切れないようにする
        double want = Math.Max(120, size * width);
        double avail = ReaderPreview.ActualWidth - ReaderPreview.Padding.Left - ReaderPreview.Padding.Right
                       - ReaderPreview.BorderThickness.Left - ReaderPreview.BorderThickness.Right;
        bool shrunk = avail > 0 && want > avail;
        ReaderPreviewInner.Width = avail > 0 ? Math.Min(want, avail) : want;
        ReaderPreviewNote.Text = ReaderVerticalCheck.IsChecked == true
            ? "プレビュー（縦書きは、実際の画面でだけ縦に表示されます）"
            : shrunk
                ? $"プレビュー（枠に収めて表示しています。実際の画面では、1行 {width} 文字の幅になります）"
                : "プレビュー（本文の幅は「1行の文字数」に合わせています）";
    }

    private void ReaderReset_Click(object s, RoutedEventArgs e)
    {
        var def = new SettingsData();
        def.ReaderAutoHosts = ReaderAutoBox.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();   // サイトの一覧は残す
        LoadReader(def);
    }

    private void SaveReader(SettingsData d)
    {
        d.ReaderTheme = PickedValue(ReaderThemeBox, ReaderThemeChoices);
        d.ReaderFont = PickedValue(ReaderFontBox, ReaderFontChoices);
        d.ReaderAlign = PickedValue(ReaderAlignBox, ReaderAlignChoices);
        d.ReaderParagraphSpacing = int.Parse(PickedValue(ReaderParaBox, ReaderParaChoices));
        d.ReaderFontSize = Picked(ReaderSizeBox, d.ReaderFontSize);
        d.ReaderLineHeight = Picked(ReaderLhBox, d.ReaderLineHeight);
        d.ReaderWidth = Picked(ReaderWidthBox, d.ReaderWidth);
        d.ReaderSpeechRate = Picked(ReaderRateBox, d.ReaderSpeechRate);
        if (ReaderScript.IsHex(ReaderBgBox.Text)) d.ReaderBg = ReaderBgBox.Text.Trim();
        if (ReaderScript.IsHex(ReaderFgBox.Text)) d.ReaderFg = ReaderFgBox.Text.Trim();
        d.ReaderCustomFont = ReaderCustomFontBox.Text ?? "";
        if (d.ReaderFont == "Custom" && ReaderScript.CleanFontName(d.ReaderCustomFont).Length == 0) d.ReaderFont = "Mincho";
        d.ReaderIndent = ReaderIndentCheck.IsChecked == true;
        d.ReaderVertical = ReaderVerticalCheck.IsChecked == true;
        d.ReaderShowImages = ReaderImagesCheck.IsChecked == true;
        d.ReaderShowLinks = ReaderLinksCheck.IsChecked == true;
        d.ReaderShowMeta = ReaderMetaCheck.IsChecked == true;
        d.ReaderShowButton = ReaderButtonCheck.IsChecked == true;
        d.ReaderAutoHosts = ReaderAutoBox.Text.Split('\n')
            .Select(x => x.Trim())
            .Select(x => Uri.TryCreate(x, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : x.Trim('/'))
            .Where(x => x.Length > 0 && !x.Contains(' ')).ToList();
    }

    private void DefaultBrowser_Click(object s, RoutedEventArgs e)
    {
        try
        {
            DefaultBrowser.Register();
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "登録できませんでした。\n" + ex.Message, "環境設定");
            return;
        }
        if (RetroMessage.Show(this,
            "NetCompass を、既定のブラウザーの候補として登録しました。\n\n" +
            "Windows の仕様で、最後の切り替えはご自身で行う必要があります。\n" +
            "「既定のアプリ」画面を開きますので、NetCompass を選んでください。",
            "既定のブラウザー", confirm: true))
            DefaultBrowser.OpenSystemSettings();
    }

    private void StartMenu_Click(object s, RoutedEventArgs e)
    {
        bool existed;
        try
        {
            existed = StartMenuShortcut.Create();
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "登録できませんでした。\n" + ex.Message, "環境設定");
            return;
        }
        RetroMessage.Show(this,
            (existed
                ? "スタートメニューのショートカットを、いまの NetCompass の場所に更新しました。"
                : "スタートメニューに NetCompass を登録しました。") +
            "\n\nWindows の検索に表示されるまで、数分かかることがあります。\n" +
            "（ショートカットは、アンインストール時に次の場所から削除してください）\n" +
            StartMenuShortcut.ShortcutPath,
            "スタートメニュー");
    }

    private void UsePortalHome_Click(object s, RoutedEventArgs e) => HomeBox.Text = PortalPage.Marker;

    private void BrowseFolder_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "ダウンロードの保存先" };
        if (System.IO.Directory.Exists(DownloadFolderBox.Text.Trim())) dlg.InitialDirectory = DownloadFolderBox.Text.Trim();
        if (dlg.ShowDialog(this) == true) DownloadFolderBox.Text = dlg.FolderName;
    }

    private void ResetAll_Click(object s, RoutedEventArgs e)
    {
        if (!RetroMessage.Show(this,
            "環境設定をすべて初期値に戻します。\nよろしいですか？\n（お気に入り・履歴・ログイン情報は消えません）",
            "環境設定", confirm: true)) return;
        App.Settings.Reset();
        RetroMessage.Show(this, "初期値に戻しました。プロキシなどの詳細設定は、再起動すると反映されます。", "環境設定");
        SettingsApplied?.Invoke(this, EventArgs.Empty);
        SubWindow.Accept(this);
    }

    private void ResetPermissions_Click(object s, RoutedEventArgs e)
    {
        SiteStore.ClearPermissions();
        RetroMessage.Show(this, "サイトに許可・ブロックした内容をリセットしました。\n（ポップアップ・広告ブロック・拡大率のサイトごとの設定は残っています）", "環境設定");
    }

    private void Passwords_Click(object s, RoutedEventArgs e)
        => PasswordsWindow.OpenVerified(this);

    private void SiteSettings_Click(object s, RoutedEventArgs e)
        => SubWindow.Open(new SiteSettingsWindow { Owner = this });

    private void UserScripts_Click(object s, RoutedEventArgs e)
        => SubWindow.Open(new UserScriptsWindow { Owner = this });

    public event EventHandler? SettingsApplied;

    private void Apply_Click(object s, RoutedEventArgs e)
    {
        SaveSettings();
        SettingsApplied?.Invoke(this, EventArgs.Empty);
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        SaveSettings();
        SettingsApplied?.Invoke(this, EventArgs.Empty);
        SubWindow.Accept(this);
    }

    private void SaveSettings()
    {
        var d = App.Settings.Data;
        var current = Snapshot(d);
        var before = (d.ProxyServer, d.Language, d.DisableGpu, d.AutoplayPolicy, d.FontStandard, d.FontSerif, d.FontSansSerif, d.FontFixed, d.FontMath, d.BlockWebRtcIp, d.DisableQuic, d.DisableSmoothScroll, d.NoBackgroundThrottle, d.DisableMediaKeys);   // 再起動が必要な項目が変わったか調べるため
        var home = HomeBox.Text.Trim();
        d.HomeUrl = home.Length == 0 ? "https://www.bing.com/" : PortalPage.IsPortal(home) ? PortalPage.Marker : home;
        d.NewTabUrl = NewTabBox.Text.Trim();
        if (NewTabPortal.IsChecked == true) { d.NewTabUrl = PortalPage.Marker; d.NewTabMode = "Custom"; }
        else d.NewTabMode = NewTabBlank.IsChecked == true ? "Blank"
                     : NewTabCustom.IsChecked == true && d.NewTabUrl.Length > 0 ? "Custom" : "Home";
        d.SearchEngine = EngineBox.SelectedItem as string ?? "Bing";
        if (_menuBarMetro) d.HideMenuBarMetro = HideMenuBarCheck.IsChecked == true;
        else d.HideMenuBar = HideMenuBarCheck.IsChecked == true;
        d.ShowMenuMoreButton = MenuMoreCheck.IsChecked == true;
        d.MetroMenuStagger = MetroMenuStaggerRadio.IsChecked == true;
        d.RestoreSession = RestoreCheck.IsChecked == true;
        d.LazyRestore = LazyRestoreCheck.IsChecked == true;
        d.WatchTrayTip = WatchTrayTipCheck.IsChecked == true;
        d.StartupTabSet = StartupSetBox.SelectedIndex > 0 ? (string)StartupSetBox.SelectedItem : "";
        d.SleepTabs = SleepCheck.IsChecked == true;
        d.SleepAfterMinutes = Picked(SleepMinutesBox, d.SleepAfterMinutes);
        if (PwIdleBox.SelectedIndex >= 0 && PwIdleBox.SelectedIndex < PwIdleList.Count) d.PasswordIdleCloseMinutes = PwIdleList[PwIdleBox.SelectedIndex].Minutes;
        d.RestoreSleepState = RestoreSleepStateCheck.IsChecked == true;
        d.RestoreSleepForms = RestoreSleepFormsCheck.IsChecked == true;
        d.BlockAds = AdBlockCheck.IsChecked == true;
        d.AutoCheckUpdate = AutoUpdateCheck.IsChecked == true;
        d.SaveAutofill = AutofillCheck.IsChecked == true;
        var targetBefore = (d.TranslateTarget, d.TranslatorRegion, d.TranslatorEngine);
        d.TranslatorEngine = EngineAt(TranslatorEngineBox.SelectedIndex);   // キーの保存先が変わるので、キーより先に反映する
        int ti = TranslateTargetBox.SelectedIndex;
        if (ti >= 0 && ti < TranslationLanguages.All.Length) d.TranslateTarget = TranslationLanguages.All[ti].Code;
        d.TranslatorRegion = TranslatorRegionBox.Text.Trim();
        var newKey = TranslatorKeyBox.Password.Trim();
        if (newKey.Length > 0)
        {
            if (!TranslatorSecret.Save(newKey)) RetroMessage.Show(this, "APIキーを保存できませんでした。", "翻訳");
            else TranslatorKeyDelete.IsChecked = false;
            TranslatorKeyBox.Clear();
            TranslationService.ClearCache();
        }
        else if (TranslatorKeyDelete.IsChecked == true) { TranslatorSecret.Delete(); TranslationService.ClearCache(); TranslatorKeyDelete.IsChecked = false; }
        if (targetBefore != (d.TranslateTarget, d.TranslatorRegion, d.TranslatorEngine)) TranslationService.ClearCache();
        d.SaveHistory = HistoryCheck.IsChecked == true;
        bool indexBefore = d.IndexPageText;
        d.IndexPageText = IndexPageTextCheck.IsChecked == true;
        // 本文の保存をやめたとき、すでに保存した分を残すか確かめる（残したままだと、オフにしたつもりでも本文が端末に残る）
        if (indexBefore && !d.IndexPageText && PageIndex.HasData
            && RetroMessage.Show(this, "保存済みのページの本文も削除しますか？", "環境設定", confirm: true))
            PageIndex.Clear();
        d.BlockPopups = PopupCheck.IsChecked == true;
        d.AnnouncementToastOff = AnnounceToastOffCheck.IsChecked == true;
        d.BlockNotifications = BlockNotifyCheck.IsChecked == true;
        d.UserAgent = AgentBox.SelectedItem as string ?? "標準";

        // 詳細な設定
        d.CustomSearchUrl = CustomSearchBox.Text.Trim();
        var keywordLines = SearchKeywordBox.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        d.SearchKeywords = KeywordSearch.Clean(keywordLines);
        var droppedKeywords = keywordLines.Count - d.SearchKeywords.Count;
        d.CustomUserAgent = CustomUaBox.Text.Trim();
        d.DefaultZoom = Picked(ZoomBox, d.DefaultZoom);
        d.ColorScheme = PickedValue(SchemeBox, SchemeChoices);
        d.TrackingPrevention = PickedValue(TrackBox, TrackChoices);
        d.NewTabPosition = PickedValue(NewTabPosBox, NewTabPosChoices);
        d.AutoplayPolicy = PickedValue(AutoplayBox, AutoplayChoices);
        d.BlockExternalApps = ExternalCheck.IsChecked == true;
        d.DevToolsEnabled = DevToolsCheck.IsChecked == true;
        d.ClearHistoryOnExit = ClearHistoryCheck.IsChecked == true;
        d.ClearCookiesOnExit = ClearCookiesCheck.IsChecked == true;
        d.ClearCacheOnExit = ClearCacheCheck.IsChecked == true;
        d.DownloadFolder = DownloadFolderBox.Text.Trim();
        d.AskDownloadLocation = AskDownloadCheck.IsChecked == true;
        d.MiddleWheelTabSwitch = MiddleWheelCheck.IsChecked == true;
        d.TranslateContinue = TranslateContinueCheck.IsChecked == true;
        d.FastDownload = FastDownloadCheck.IsChecked == true;
        d.FastDownloadConnections = Picked(FastConnBox, 8);
        var proxy = ProxyBox.Text.Trim();
        var language = LanguageBox.Text.Trim();
        bool badProxy = !SettingsData.IsSafeProxy(proxy), badLanguage = !SettingsData.IsSafeLanguage(language);
        if (!badProxy) d.ProxyServer = proxy;
        if (!badLanguage) d.Language = language;
        d.DisableGpu = DisableGpuCheck.IsChecked == true;
        d.BlockWebRtcIp = WebRtcCheck.IsChecked == true;
        d.DisableQuic = QuicCheck.IsChecked == true;
        d.NavigationClickSound = ClickSoundCheck.IsChecked == true;
        d.HighlightDomain = DomainCheck.IsChecked == true;
        d.StatusBarMode = StatusBarModeBox.SelectedValue as string ?? "Show";
        d.SystemTitleBar = SystemTitleBarCheck.IsChecked == true;
        d.MetroFilledFileMenu = MetroFileCheck.IsChecked == true;
        d.MetroWin10Caption = MetroCaptionCheck.IsChecked == true;
        d.DisableSmoothScroll = SmoothCheck.IsChecked == true;
        d.NoBackgroundThrottle = ThrottleCheck.IsChecked == true;
        d.DisableMediaKeys = MediaKeyCheck.IsChecked == true;
        d.AllowZoomControl = ZoomCtlCheck.IsChecked == true;
        d.AllowPinchZoom = PinchCheck.IsChecked == true;
        d.AllowSwipeNav = SwipeCheck.IsChecked == true;
        d.FontStandard = FontPrefs.Clean(FontStandardBox.Text); d.FontSerif = FontPrefs.Clean(FontSerifBox.Text);
        d.FontSansSerif = FontPrefs.Clean(FontSansBox.Text); d.FontFixed = FontPrefs.Clean(FontFixedBox.Text);
        d.FontMath = FontPrefs.Clean(FontMathBox.Text);
        d.ForceFontEnabled = ForceFontCheck.IsChecked == true;
        d.ForceFontName = FontPrefs.Clean(ForceFontBox.Text);
        d.ForceFontKeepCode = ForceFontKeepCodeCheck.IsChecked == true;

        // 多段タブ（オンにした状態も、各項目の値も、ここで保存される）
        d.DoubleClickCloseTab = DoubleClickCloseCheck.IsChecked == true;
        if (_tabDragMetro) d.TabDragAnimationMetro = TabDragAnimationCheck.IsChecked == true;
        else d.TabDragAnimation = TabDragAnimationCheck.IsChecked == true;
        d.MultiRowTabs = MultiRowCheck.IsChecked == true;
        d.MaxTabRows = Picked(MaxRowsBox, d.MaxTabRows);
        d.TabWidth = Picked(TabWidthBox, d.TabWidth);
        d.TabMinWidth = Picked(TabMinWidthBox, d.TabMinWidth);   // 幅より大きいときは Normalize() が幅に合わせる
        d.StretchTabs = StretchCheck.IsChecked == true;
        d.SelectedRowToBottom = RowToBottomCheck.IsChecked == true;
        SaveReader(d);
        KeepExternalChanges(d, current);
        App.Settings.Save();
        if (before != (d.ProxyServer, d.Language, d.DisableGpu, d.AutoplayPolicy, d.FontStandard, d.FontSerif, d.FontSansSerif, d.FontFixed, d.FontMath, d.BlockWebRtcIp, d.DisableQuic, d.DisableSmoothScroll, d.NoBackgroundThrottle, d.DisableMediaKeys))
            RetroMessage.Show(this, "プロキシ・言語・自動再生・ハードウェアアクセラレーション・規定フォント・詳細設定の通信と動作の変更は、NetCompass を再起動すると反映されます。", "環境設定");
        if (badProxy || badLanguage)
            RetroMessage.Show(this, "プロキシまたは言語に使えない文字（空白・引用符など）があるため、その項目は変更しませんでした。\n\n例: http://127.0.0.1:8080 / ja / en-US", "環境設定");
        if (droppedKeywords > 0)
            RetroMessage.Show(this, "検索キーワードのうち " + droppedKeywords + " 行は、形式が正しくない（または多すぎる）ため、保存されませんでした。\n\n書式: キーワード URL（URL の検索語の位置に {q}）\n例: y https://www.youtube.com/results?search_query={q}", "環境設定");
    }

    private void Toolbar_Click(object s, RoutedEventArgs e) => ToolbarEditWindow.Show(this);

    private void GasSetup_Click(object s, RoutedEventArgs e)
        => GasSetupWindow.Show(this, () =>
        {
            // この画面の「OK」で元のサービスに戻らないように、表示も合わせる
            TranslatorEngineBox.SelectedIndex = 2;
            TranslatorKeyBox.Clear();
            TranslatorKeyDelete.IsChecked = false;
            TranslatorKeyState.Text = "保存済みです（変えるときだけ、新しいキーを入力してください）";
        });

    private static string EngineAt(int index) => index switch { 1 => "deepl", 2 => "gas", _ => "microsoft" };

    // 翻訳サービスを切り替えたら、入力中のキーを消して、そのサービスのキーの状態を表示する
    private void TranslatorEngineBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (TranslatorRegionBox == null || TranslatorKeyState == null) return;
        var engine = EngineAt(TranslatorEngineBox.SelectedIndex);
        TranslatorKeyBox.Clear();
        TranslatorKeyDelete.IsChecked = false;
        TranslatorRegionBox.IsEnabled = engine == "microsoft";
        var file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NetCompass", TranslatorSecret.FileNameFor(engine));
        TranslatorKeyState.Text = System.IO.File.Exists(file) ? "保存済みです（変えるときだけ、新しいキーを入力してください）" : "未設定です";
    }
}
