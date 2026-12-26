using System.Windows;

namespace NetCompass;

// 環境設定の値を、画面の部品へ読み込む処理（カテゴリごと）と、「このカテゴリを初期値に戻す」。
//   ・開くときは保存されている値、初期化のときは new SettingsData() の値を、同じ処理で読み込む（初期値はここでは決めない）
//   ・初期化は画面の上だけで行い、OK を押すと保存される（キャンセルで取り消せる）
public partial class SettingsWindow
{
    private bool _menuBarMetro, _tabDragMetro;   // 表示したときのテーマ（開いたまま切り替えても、そのテーマ側に保存する）

    private void LoadAllCategories(SettingsData d)
    {
        LoadGeneral(d);
        LoadTabs(d);
        LoadSearch(d);
        LoadBrowse(d);
        LoadTranslate(d);
        LoadPrivacy(d);
        LoadDownload(d);
        LoadFont(d);
        LoadAdvanced(d);
        LoadReader(d);
    }

    private void LoadGeneral(SettingsData d)
    {
        StartupSetBox.Items.Clear();
        HomeBox.Text = d.HomeUrl;
        NewTabBox.Text = d.NewTabUrl;
        bool portalNewTab = d.NewTabMode == "Custom" && PortalPage.IsPortal(d.NewTabUrl);
        NewTabHome.IsChecked = d.NewTabMode != "Blank" && d.NewTabMode != "Custom";
        NewTabBlank.IsChecked = d.NewTabMode == "Blank";
        NewTabPortal.IsChecked = portalNewTab;
        NewTabCustom.IsChecked = d.NewTabMode == "Custom" && !portalNewTab;
        if (portalNewTab) NewTabBox.Text = "";
        HideMenuBarCheck.IsChecked = (_menuBarMetro = ThemeManager.IsMetro) ? d.HideMenuBarMetro : d.HideMenuBar;
        MenuMoreCheck.IsChecked = d.ShowMenuMoreButton;
        MetroMenuAppBar.IsChecked = !d.MetroMenuStagger;
        MetroMenuStaggerRadio.IsChecked = d.MetroMenuStagger;
        RestoreCheck.IsChecked = d.RestoreSession;
        LazyRestoreCheck.IsChecked = d.LazyRestore;
        WatchTrayTipCheck.IsChecked = d.WatchTrayTip;
        StartupSetBox.Items.Add("（指定しない）");
        foreach (var ts in TabSetStore.Sets) StartupSetBox.Items.Add(ts.Name);
        StartupSetBox.SelectedItem = TabSetStore.Find(d.StartupTabSet)?.Name ?? "（指定しない）";
    }

    private void LoadTabs(SettingsData d)
    {
        MiddleWheelCheck.IsChecked = d.MiddleWheelTabSwitch;
        SleepCheck.IsChecked = d.SleepTabs;
        FillNumbers(SleepMinutesBox, SleepChoices, d.SleepAfterMinutes);
        RestoreSleepStateCheck.IsChecked = d.RestoreSleepState;
        RestoreSleepFormsCheck.IsChecked = d.RestoreSleepForms;
        FillChoices(NewTabPosBox, NewTabPosChoices, d.NewTabPosition);
        DoubleClickCloseCheck.IsChecked = d.DoubleClickCloseTab;
        TabDragAnimationCheck.IsChecked = (_tabDragMetro = ThemeManager.IsMetro) ? d.TabDragAnimationMetro : d.TabDragAnimation;
        MultiRowCheck.IsChecked = d.MultiRowTabs;
        FillNumbers(MaxRowsBox, RowChoices, d.MaxTabRows);
        FillNumbers(TabWidthBox, WidthChoices, d.TabWidth);
        FillNumbers(TabMinWidthBox, MinWidthChoices, d.TabMinWidth);
        StretchCheck.IsChecked = d.StretchTabs;
        RowToBottomCheck.IsChecked = d.SelectedRowToBottom;
    }

    private void LoadSearch(SettingsData d)
    {
        EngineBox.Items.Clear();
        foreach (var name in SettingsStore.EngineNames) EngineBox.Items.Add(name);
        EngineBox.SelectedItem = d.SearchEngine;
        if (EngineBox.SelectedItem == null) EngineBox.SelectedIndex = 0;
        CustomSearchBox.Text = d.CustomSearchUrl;
        SearchKeywordBox.Text = string.Join(Environment.NewLine, d.SearchKeywords);
    }

    private void LoadBrowse(SettingsData d)
    {
        AgentBox.Items.Clear();
        AdBlockCheck.IsChecked = d.BlockAds;
        AutoUpdateCheck.IsChecked = d.AutoCheckUpdate;
        PopupCheck.IsChecked = d.BlockPopups;
        AnnounceToastOffCheck.IsChecked = d.AnnouncementToastOff;
        BlockNotifyCheck.IsChecked = d.BlockNotifications;
        foreach (var name in SettingsStore.AgentNames) AgentBox.Items.Add(name);
        AgentBox.SelectedItem = d.UserAgent;
        if (AgentBox.SelectedItem == null) AgentBox.SelectedIndex = 0;
        CustomUaBox.Text = d.CustomUserAgent;
        FillNumbers(ZoomBox, ZoomChoices, d.DefaultZoom);
        FillChoices(SchemeBox, SchemeChoices, d.ColorScheme);
        FillChoices(TrackBox, TrackChoices, d.TrackingPrevention);
        ExternalCheck.IsChecked = d.BlockExternalApps;
        DevToolsCheck.IsChecked = d.DevToolsEnabled;
    }

    private void LoadTranslate(SettingsData d)
    {
        TranslateContinueCheck.IsChecked = d.TranslateContinue;
        TranslatorEngineBox.SelectedIndex = d.TranslatorEngine switch { "deepl" => 1, "gas" => 2, _ => 0 };
        TranslateTargetBox.Items.Clear();
        foreach (var lang in TranslationLanguages.All) TranslateTargetBox.Items.Add(lang.Name);
        TranslateTargetBox.SelectedIndex = Math.Max(0, Array.FindIndex(TranslationLanguages.All, l => l.Code == d.TranslateTarget));
        TranslatorRegionBox.Text = d.TranslatorRegion;
        TranslatorKeyState.Text = TranslatorSecret.Exists ? "保存済みです（変えるときだけ、新しいキーを入力してください）" : "未設定です";
    }

    private void LoadPrivacy(SettingsData d)
    {
        PwIdleBox.Items.Clear();
        AutofillCheck.IsChecked = d.SaveAutofill;
        {
            var list = PwIdleChoices.ToList();
            if (!list.Any(c => c.Minutes == d.PasswordIdleCloseMinutes)) list.Add(($"{d.PasswordIdleCloseMinutes}分", d.PasswordIdleCloseMinutes));   // settings.json を手で書き換えた値
            foreach (var c in list) PwIdleBox.Items.Add(c.Label);
            PwIdleBox.SelectedIndex = list.FindIndex(c => c.Minutes == d.PasswordIdleCloseMinutes);
            PwIdleList = list;
        }
        HistoryCheck.IsChecked = d.SaveHistory;
        IndexPageTextCheck.IsChecked = d.IndexPageText;
        ClearHistoryCheck.IsChecked = d.ClearHistoryOnExit;
        ClearCookiesCheck.IsChecked = d.ClearCookiesOnExit;
        ClearCacheCheck.IsChecked = d.ClearCacheOnExit;
    }

    private void LoadDownload(SettingsData d)
    {
        FastConnBox.Items.Clear();
        DownloadFolderBox.Text = d.DownloadFolder;
        AskDownloadCheck.IsChecked = d.AskDownloadLocation;
        FastDownloadCheck.IsChecked = d.FastDownload;
        foreach (var n in FastConnChoices) FastConnBox.Items.Add(n);
        FastConnBox.SelectedItem = FastConnChoices.Contains(d.FastDownloadConnections) ? d.FastDownloadConnections : 8;
    }

    private void LoadFont(SettingsData d)
    {
        var fontNames = FontPrefs.InstalledFonts();
        foreach (var (box, val) in new[] { (FontStandardBox, d.FontStandard), (FontSerifBox, d.FontSerif), (FontSansBox, d.FontSansSerif), (FontFixedBox, d.FontFixed), (FontMathBox, d.FontMath) })
        {
            box.ItemsSource = fontNames;
            box.Text = val;
        }
        ForceFontCheck.IsChecked = d.ForceFontEnabled;
        ForceFontBox.ItemsSource = fontNames;
        ForceFontBox.Text = d.ForceFontName;
        ForceFontKeepCodeCheck.IsChecked = d.ForceFontKeepCode;
    }

    private void LoadAdvanced(SettingsData d)
    {
        FillChoices(AutoplayBox, AutoplayChoices, d.AutoplayPolicy);
        ProxyBox.Text = d.ProxyServer;
        LanguageBox.Text = d.Language;
        DisableGpuCheck.IsChecked = d.DisableGpu;
        WebRtcCheck.IsChecked = d.BlockWebRtcIp;
        QuicCheck.IsChecked = d.DisableQuic;
        ClickSoundCheck.IsChecked = d.NavigationClickSound;
        DomainCheck.IsChecked = d.HighlightDomain;
        StatusBarModeBox.SelectedValue = d.StatusBarMode;
        SystemTitleBarCheck.IsChecked = d.SystemTitleBar;
        MetroFileCheck.IsChecked = d.MetroFilledFileMenu;
        MetroCaptionCheck.IsChecked = d.MetroWin10Caption;
        SmoothCheck.IsChecked = d.DisableSmoothScroll;
        ThrottleCheck.IsChecked = d.NoBackgroundThrottle;
        MediaKeyCheck.IsChecked = d.DisableMediaKeys;
        ZoomCtlCheck.IsChecked = d.AllowZoomControl;
        PinchCheck.IsChecked = d.AllowPinchZoom;
        SwipeCheck.IsChecked = d.AllowSwipeNav;
    }

    /// <summary>カテゴリの区画に対応する読み込み処理（設定項目が無いカテゴリは null）</summary>
    private Action<SettingsData>? LoaderOf(object page)
    {
        if (page == Section0) return LoadGeneral;
        if (page == Section1) return LoadTabs;
        if (page == Section2) return LoadSearch;
        if (page == Section3) return LoadBrowse;
        if (page == Section4) return LoadReader;
        if (page == Section6) return LoadTranslate;
        if (page == Section7) return LoadPrivacy;
        if (page == Section8) return LoadDownload;
        if (page == Section9) return LoadFont;
        if (page == Section10) return LoadAdvanced;
        return null;
    }

    private void ResetCategory_Click(object s, RoutedEventArgs e)
    {
        int idx = CategoryList.SelectedIndex;
        if (idx < 0 || idx >= _pages.Count) return;
        var page = _pages[idx];
        var load = LoaderOf(page);
        if (load == null) return;
        var name = page.Tag as string ?? "";
        var note = page == Section2 ? "\n（登録した検索キーワードも消えます）"
                 : page == Section4 ? "\n（常にリーダーモードで開くサイトの一覧も消えます）"
                 : page == Section6 ? "\n（保存済みのAPIキーは消えません）"
                 : page == Section7 ? "\n（保存したパスワード・サイトごとの権限・履歴は消えません）"
                 : "";
        if (!RetroMessage.Show(this,
            $"「{name}」カテゴリの設定を初期値に戻します。\nほかのカテゴリは変わりません。よろしいですか？{note}\n\nOK を押すと保存されます。",
            "環境設定", confirm: true)) return;
        load(new SettingsData());
        if (page == Section6) { TranslatorKeyBox.Clear(); TranslatorKeyDelete.IsChecked = false; }
    }
}
