using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── アドレスバーの入力補完（お気に入り・履歴） ─────────

    private bool _addrSilent;               // プログラムが文字を入れたときは候補を出し直さない
    private string _addrOriginal = "";      // 候補を選ぶ前にユーザーが入力していた文字

    private void SetAddressText(string text)
    {
        _addrSilent = true;
        AddressBox.Text = text;
        AddressBox.CaretIndex = text.Length;
        _addrSilent = false;
    }

    private void CloseAddressSuggest()
    {
        _addrSearchTimer.Stop();
        _addrSearchCts?.Cancel();
        AddressSuggestPopup.IsOpen = false;
    }

    private readonly DispatcherTimer _addrSearchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private CancellationTokenSource? _addrSearchCts;
    private List<AddressSuggestion> _addrLocal = new();     // 手元（お気に入り・履歴・タブ・人気サイト）の候補

    private void AddressBox_TextChanged(object s, TextChangedEventArgs e)
    {
        if (_addrSilent || !AddressBox.IsKeyboardFocusWithin) return;

        string typed = AddressBox.Text;
        _addrOriginal = typed;
        _addrSearchTimer.Stop();
        _addrSearchCts?.Cancel();
        if (typed.Trim().Length == 0) { CloseAddressSuggest(); return; }

        var openTabs = _tabs.Select(t => (Url: TabUrl(t) ?? "", Title: t.Title)).Where(t => t.Url.Length > 0).ToList();
        _addrLocal = AddressSuggestService.Query(typed, openTabs, out var inline);
        bool inserted = e.Changes.Any(c => c.AddedLength > 0);      // Backspace / Delete のときは補わない

        if (inserted && inline != null && InternalRows(typed).Count == 0 && AddressBox.CaretIndex == typed.Length)
        {
            _addrSilent = true;
            AddressBox.Text = inline;
            AddressBox.Select(typed.Length, inline.Length - typed.Length);
            _addrSilent = false;
        }

        ShowAddressList(null);
        // 検索候補は、少し待ってから（打ち終わりを待って）取得する
        if (!IsStealth && _current?.IsStealth != true
            && AddressSuggestService.WantsSearchRows(typed) && InternalRows(typed).Count == 0
            && SuggestService.IsSupported(App.Settings.Data.SearchEngine)) _addrSearchTimer.Start();
    }

    private static List<AddressSuggestion> InternalRows(string typed)
    {
        var t = typed.TrimStart();
        if (!t.StartsWith("netc", StringComparison.OrdinalIgnoreCase)) return new();
        return new[] { ("newtab", "新しいタブ"), ("about", "NetCompass について"), ("help", "ヘルプ"), ("net", "接続テスト") }
            .Select(x => (Url: "netcompass://" + x.Item1, Title: x.Item2))
            .Where(x => x.Url.StartsWith(t, StringComparison.OrdinalIgnoreCase))
            .Select(x => new AddressSuggestion(x.Url, x.Title, "NetCompass", x.Url))
            .ToList();
    }

    /// <summary>手元の候補 + 検索の行（「○○を検索」と、検索エンジンの候補）を、候補の一覧に出す</summary>
    private void ShowAddressList(IEnumerable<string>? searchPhrases)
    {
        var list = AddressSuggestService.Compose(_addrOriginal, _addrLocal, searchPhrases,
            App.Settings.Data.SearchEngine, App.Settings.SearchTemplate);
        // 検索キーワードに一致したときは、そのサイトでの検索を先頭に出す（↑↓で選んでも、アドレス欄の文字は入力したまま）
        if (KeywordSearch.TryMatch(_addrOriginal, App.Settings.Data.SearchKeywords) is { } kw)
            list.Insert(0, new AddressSuggestion(kw.Url, kw.Query, "キーワード検索", kw.Host + "で検索", _addrOriginal.Trim()) { IsSearch = true });
        // netcompass:// と打っているあいだは、内部ページだけを候補にする
        var internalRows = InternalRows(_addrOriginal);
        if (internalRows.Count > 0) list = internalRows;
        bool calc = UpdateCalcCard(AddressCalcCard, AddressCalcExpr, AddressCalcResult, AddressCalcCopyBtn, _addrOriginal);
        if (list.Count == 0 && !calc) { CloseAddressSuggest(); return; }
        AddressSuggestList.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AddressSuggestList.ItemsSource = list;
        AddressSuggestList.SelectedIndex = -1;
        AddressSuggestPopup.IsOpen = true;
    }

    private async Task ShowAddressSearchRowsAsync()
    {
        _addrSearchCts?.Cancel();
        var cts = _addrSearchCts = new CancellationTokenSource();
        string q = _addrOriginal.Trim();
        if (q.Length == 0 || !AddressBox.IsKeyboardFocusWithin) return;

        var phrases = await SuggestService.GetAsync(App.Settings.Data.SearchEngine, q, cts.Token);
        if (cts.IsCancellationRequested || !AddressBox.IsKeyboardFocusWithin) return;
        if (_addrOriginal.Trim() != q) return;                       // 待っている間に入力が変わった
        if (AddressSuggestList.SelectedIndex >= 0) return;           // ↑↓で選んでいる最中は、一覧を差し替えない
        ShowAddressList(phrases);
    }

    private void AddressBox_PreviewKeyDown(object s, KeyEventArgs e)
    {
        if (!AddressSuggestPopup.IsOpen)
        {
            // Esc：打ちかけの文字を捨てて、いまのページのアドレスに戻す（変えていなければ、Esc はほかの働きに渡す）
            if (e.Key == Key.Escape && _current != null && AddressBox.Text != DisplayUrl(_current))
            {
                SetAddressText(DisplayUrl(_current));
                AddressBox.SelectAll();
                e.Handled = true;
            }
            return;
        }
        int n = AddressSuggestList.Items.Count;
        switch (e.Key)
        {
            case Key.Down:
            case Key.Up:
            {
                int i = AddressSuggestList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                if (i >= n) i = -1;
                if (i < -1) i = n - 1;
                AddressSuggestList.SelectedIndex = i;
                if (i >= 0)
                {
                    AddressSuggestList.ScrollIntoView(AddressSuggestList.Items[i]);
                    SetAddressText(((AddressSuggestion)AddressSuggestList.Items[i]).Fill);
                }
                else SetAddressText(_addrOriginal);
                e.Handled = true;
                break;
            }
            case Key.Enter:
                if (AddressSuggestList.SelectedItem is AddressSuggestion pick)
                {
                    CloseAddressSuggest();
                    NavigateTo(pick.Url);
                    e.Handled = true;
                }
                break;
            case Key.Escape:
                CloseAddressSuggest();
                e.Handled = true;
                break;
        }
    }

    private void AddressBox_LostFocus(object s, KeyboardFocusChangedEventArgs e) => CloseAddressSuggest();

    private void AddressSuggestList_MouseDown(object s, MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d != null && d is not ListBoxItem)
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        if (d is ListBoxItem item && item.DataContext is AddressSuggestion pick)
        {
            CloseAddressSuggest();
            NavigateTo(pick.Url);
            e.Handled = true;
        }
    }
    private void AddressBox_GotFocus(object s, RoutedEventArgs e)
        => Dispatcher.BeginInvoke(new Action(AddressBox.SelectAll), DispatcherPriority.Input);

    // まだフォーカスが無いときのクリックは、キャレットを置かずに全選択だけにする
    // （すでにフォーカス中なら通常どおり、クリック位置にカーソルが入る）
    private void AddressBox_PreviewMouseDown(object s, MouseButtonEventArgs e)
    {
        if (AddressBox.IsKeyboardFocusWithin) return;
        e.Handled = true;
        AddressBox.Focus();
    }

    // ───────── 検索ボックスの検索候補 ─────────

    private readonly DispatcherTimer _suggestTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private CancellationTokenSource? _suggestCts;
    private bool _suggestSilent;        // プログラムが文字を入れたときは候補を出し直さない
    private string _suggestOriginal = "";

    private void SetSearchText(string text)
    {
        _suggestSilent = true;
        SearchBox.Text = text;
        SearchBox.CaretIndex = text.Length;
        _suggestSilent = false;
    }

    private void SearchBox_TextChanged(object s, TextChangedEventArgs e)
    {
        if (_suggestSilent) return;
        _suggestOriginal = SearchBox.Text;
        _suggestTimer.Stop();
        if (SearchBox.Text.Trim().Length == 0) { CloseSuggest(); return; }
        // 数式なら、検索候補を待たずに、すぐ計算結果を出す（検索候補はこれまでどおり、あとから下に出る）
        bool calc = UpdateCalcCard(SearchCalcCard, SearchCalcExpr, SearchCalcResult, SearchCalcCopyBtn, SearchBox.Text);
        // 結果が出る前（「30x」のように、まだ計算できない途中の式）でも、入力中の式を候補の先頭に出す
        if ((calc || Calculator.LooksLikeFormula(SearchBox.Text)) && SearchBox.IsKeyboardFocusWithin)
        {
            if (!SuggestPopup.IsOpen)
            {
                SuggestList.ItemsSource = FormulaRows(SearchBox.Text, Array.Empty<string>());
                SuggestList.Visibility = Visibility.Visible;
            }
            SuggestPopup.IsOpen = true;
        }
        else if (SuggestList.Items.Count == 0) SuggestPopup.IsOpen = false;
        _suggestTimer.Start();
    }

    private async Task ShowSuggestAsync()
    {
        _suggestCts?.Cancel();
        var cts = _suggestCts = new CancellationTokenSource();
        var q = SearchBox.Text.Trim();
        if (q.Length == 0 || !SearchBox.IsKeyboardFocusWithin) return;

        var list = IsStealth || _current?.IsStealth == true ? new List<string>()   // Stealth は入力中の文字を送らない
            : await SuggestService.GetAsync(App.Settings.Data.SearchEngine, q, cts.Token);
        if (cts.IsCancellationRequested || !SearchBox.IsKeyboardFocusWithin) return;
        bool calc = UpdateCalcCard(SearchCalcCard, SearchCalcExpr, SearchCalcResult, SearchCalcCopyBtn, SearchBox.Text);
        list = FormulaRows(SearchBox.Text, list);
        if (list.Count == 0 && !calc) { SuggestPopup.IsOpen = false; return; }
        SuggestList.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SuggestList.ItemsSource = list;
        SuggestList.SelectedIndex = -1;
        SuggestPopup.IsOpen = true;
    }

    // ───────── 計算（アドレスバー・検索バーの候補の一番上に、計算結果を出す。仕組みは Calculator.cs） ─────────

    /// <summary>検索候補の先頭に、入力中の数式そのものの行を1つ足す（結果が出る前からも選べるように）</summary>
    private static List<string> FormulaRows(string typed, IEnumerable<string> phrases)
    {
        var q = typed.Trim();
        var list = new List<string>();
        if (q.Length > 0 && Calculator.LooksLikeFormula(q)) list.Add(q);
        foreach (var p in phrases)
        {
            var t = p.Trim();
            if (t.Length == 0 || string.Equals(t, q, StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(t);
        }
        return list;
    }

    /// <summary>入力が数式なら、計算結果のカードを出して true。数式でなければ隠して false</summary>
    private static bool UpdateCalcCard(Border card, TextBlock expr, TextBlock result, Button copy, string input)
    {
        if (!Calculator.TryEvaluate(input, out var e, out var r))
        {
            card.Visibility = Visibility.Collapsed;
            return false;
        }
        expr.Text = e + " =";
        result.Text = r;
        copy.Tag = r;
        copy.Content = "コピー";
        card.Visibility = Visibility.Visible;
        return true;
    }

    /// <summary>計算結果をコピーする（入力欄からフォーカスを奪わず、候補も閉じない）</summary>
    private void CalcCopy_Click(object s, RoutedEventArgs e)
    {
        if (s is not Button b || b.Tag is not string text || text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
            b.Content = "コピーしました";
            StatusText.Text = "計算結果をコピーしました: " + text;
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.CalcCopy_Click", ex);
            StatusText.Text = "コピーできませんでした";
        }
    }

    private void CloseSuggest()
    {
        _suggestTimer.Stop();
        _suggestCts?.Cancel();
        SuggestPopup.IsOpen = false;
    }

    private void SearchBox_LostFocus(object s, KeyboardFocusChangedEventArgs e) => CloseSuggest();

    private void SearchBox_PreviewKeyDown(object s, KeyEventArgs e)
    {
        if (!SuggestPopup.IsOpen) return;
        int n = SuggestList.Items.Count;
        if (e.Key == Key.Down || e.Key == Key.Up)
        {
            int i = SuggestList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
            if (i >= n) i = -1;
            if (i < -1) i = n - 1;
            SuggestList.SelectedIndex = i;
            SetSearchText(i >= 0 ? (string)SuggestList.Items[i] : _suggestOriginal);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseSuggest();
            e.Handled = true;
        }
    }

    private void SuggestList_MouseDown(object s, MouseButtonEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d != null && d is not ListBoxItem)
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        if (d is ListBoxItem item && item.DataContext is string text)
        {
            SetSearchText(text);
            CloseSuggest();
            Search_Click(s, e);
            e.Handled = true;     // 検索ボックスからフォーカスを奪わない
        }
    }

    private void SearchBox_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CloseSuggest(); Search_Click(s, e); }
    }
    private void Search_Click(object s, RoutedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        if (q.Length == 0) return;
        _current?.WebView.CoreWebView2?.Navigate(
            App.Settings.SearchTemplate.Replace("{q}", Uri.EscapeDataString(q)));
    }

    // ───────── 履歴ドロップダウン（戻る/進むの履歴一覧） ─────────

    private void HistoryBtn_Click(object s, RoutedEventArgs e) => _ = ShowHistoryPopupAsync();

    private async Task ShowHistoryPopupAsync()
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        try
        {
            // Chromiumのナビゲーション履歴をDevTools経由で取得する
            var json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            using var doc = JsonDocument.Parse(json);
            int cur = doc.RootElement.GetProperty("currentIndex").GetInt32();
            var list = new List<HistoryItem>();
            int i = 0;
            foreach (var en in doc.RootElement.GetProperty("entries").EnumerateArray())
            {
                var url = en.GetProperty("url").GetString() ?? "";
                var title = en.GetProperty("title").GetString() ?? "";
                list.Add(new HistoryItem
                {
                    EntryId = en.GetProperty("id").GetInt32(),
                    Title = string.IsNullOrWhiteSpace(title) ? UrlHelper.ToDisplay(url) : title,
                    Url = UrlHelper.ToDisplay(url),
                    Marker = i < cur ? "◀" : i == cur ? "●" : "▶",
                });
                i++;
            }
            list.Reverse();   // 新しいものが上
            var shown = list.Take(30).ToList();
            // 休止する前に控えた「戻る」側の履歴を、いまの履歴の下（より古い側）に続けて出す（MainWindow.SleepHistory.cs）
            if (_current != null && !IsStealth)
                foreach (var saved in Enumerable.Reverse(_current.SavedBackHistory).Take(MaxSavedBackShown))
                    shown.Add(new HistoryItem
                    {
                        EntryId = -1,
                        Saved = saved,
                        Title = saved.Title,
                        Url = "休止前の履歴 ・ " + UrlHelper.ToDisplay(saved.Url),
                        Marker = "◁",
                    });
            HistoryList.ItemsSource = shown;
            HistoryList.SelectedIndex = -1;
            HistoryPopup.IsOpen = true;
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.AddressBar.ShowHistoryPopupAsync", ignoredEx1); }
    }

    private void HistoryList_SelectionChanged(object s, SelectionChangedEventArgs e) => AsyncHandler.Run(async () =>
    {
        if (HistoryList.SelectedItem is not HistoryItem item) return;
        HistoryPopup.IsOpen = false;
        if (item.Saved != null)
        {
            // 休止前に控えた履歴は WebView2 の履歴には無いので、そのページへ移動する（選んだ項目より新しい分は一覧から外れる）
            if (_current != null) NavigateToSavedHistory(_current, item.Saved);
            return;
        }
        try
        {
            await _current!.WebView.CoreWebView2.CallDevToolsProtocolMethodAsync(
                "Page.navigateToHistoryEntry", $"{{\"entryId\":{item.EntryId}}}");
        }
        catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.AddressBar.HistoryList_SelectionChanged", ignoredEx2); }
    }, "MainWindow.HistoryList_SelectionChanged");

    private void HistoryAll_Click(object s, RoutedEventArgs e)
    {
        HistoryPopup.IsOpen = false;
        ShowHistory_Click(s, e);
    }

    // ───────── アドレスバー右端：暗号化アイコン / お気に入りの星 ─────────

    private string? CurrentPageUrl()
    {
        if (_current == null || _current.ErrorUrl != null || _current.ShowingStealthStart || _current.ShowingPortal) return null;
        var src = _current.WebView.CoreWebView2?.PageUrl();
        return string.IsNullOrEmpty(src) ? null : src;
    }

    /// <summary>ステータスバー右側：いまのページの接続の状態（アドレスバーの鍵と同じ判定）。クリックで鍵と同じメニュー</summary>
    private void UpdateZone()
    {
        var src = CurrentPageUrl();
        var (text, icon, clickable) =
            _current?.ErrorUrl != null ? ("接続に問題があります", "IconZoneWarn", true)
            : _current == null || _current.ShowingPortal || _current.ShowingStealthStart || src == null || src == "about:blank" ? ("NetCompass", "IconZoneCompass", false)
            : IsCertBypassedHere(src) ? ("証明書エラーを無視中", "IconZoneWarn", true)
            : src.StartsWith("https://") ? ("保護された接続", "IconLock", true)
            : src.StartsWith("http://") ? ("保護されていない接続", "IconUnlock", true)
            : src.StartsWith("file:") ? ("このPCのファイル", "IconZoneFile", true)
            : ("その他のページ", "IconZoneFile", false);
        ZoneText.Text = text;
        ZoneImg.SetResourceReference(System.Windows.Controls.Image.SourceProperty, icon);
        ZoneBtn.IsHitTestVisible = clickable;
        ZoneBtn.Focusable = clickable;
        ZoneBtn.ToolTip = clickable ? "クリックでサイトの情報" : null;
    }

    private void UpdateSecurity()
    {
        UpdateZone();
        var src = CurrentPageUrl();
        if (src != null && IsCertBypassedHere(src))
        {
            SecurityImg.Source = (System.Windows.Media.ImageSource)FindResource("IconUnlock");
            SecurityBtn.ToolTip = "証明書に問題があるまま開いています。通信を盗み見られるおそれがあります（クリックで詳細）";
            SecurityBtn.Visibility = Visibility.Visible;
        }
        else if (src != null && src.StartsWith("https://"))
        {
            SecurityImg.Source = (System.Windows.Media.ImageSource)FindResource("IconLock");
            SecurityBtn.ToolTip = "暗号化された安全な接続です（クリックで詳細）";
            SecurityBtn.Visibility = Visibility.Visible;
        }
        else if (src != null && src.StartsWith("http://"))
        {
            SecurityImg.Source = (System.Windows.Media.ImageSource)FindResource("IconUnlock");
            SecurityBtn.ToolTip = "暗号化されていない接続です（クリックで詳細）";
            SecurityBtn.Visibility = Visibility.Visible;
        }
        else SecurityBtn.Visibility = Visibility.Collapsed;
        UpdateDomainHighlight();   // アドレスの「https://」の取り消し線
    }

    private bool IsCertBypassedHere(string url) => ErrorPage.IsCertBypassed(url, IsStealth || _current?.IsStealth == true);

    private void UpdateStar()
    {
        var src = CurrentPageUrl();
        bool on = src != null && App.Favorites.Items.Any(f => f.Url == src);
        StarImg.Source = (System.Windows.Media.ImageSource)FindResource(on ? "IconStarOn" : "IconStar");
        StarBtn.ToolTip = on ? "お気に入りに登録済み（クリックで削除）" : "お気に入りに追加 (Ctrl+D)";
        UpdateReaderBtn();
        UpdateReadLaterBtn();
    }
}
