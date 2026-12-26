using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NetCompass;

/// <summary>
/// スクラップブック（ツール → スクラップブック）。ハイライト・メモ・あとで読む を、ページごとにまとめて一覧する。
/// 左にページ、右に選んだページの書き込み。検索・種類の絞り込み・ページを開く・個別の削除ができ、
/// Markdown / HTML に書き出せる（選んだページだけ、選んでいなければ表示中のすべて）
/// </summary>
public partial class ScrapbookWindow : Window
{
    public class PageRow
    {
        public ScrapPage Page { get; set; } = null!;
        public string Title { get; set; } = "";
        public string Sub { get; set; } = "";
        public string Hl { get; set; } = "";
        public string Memo { get; set; } = "";
        public string Later { get; set; } = "";
    }

    public class ItemRow
    {
        public ScrapPage Page { get; set; } = null!;
        public string Kind { get; set; } = "";
        public string Text { get; set; } = "";
        public string FullText { get; set; } = "";
        public string Time { get; set; } = "";
        public Brush Back { get; set; } = Brushes.Transparent;
        public Brush Edge { get; set; } = Brushes.Transparent;
        public HighlightData? Highlight { get; set; }
        public MemoData? Memo { get; set; }
        public bool IsLater { get; set; }
    }

    private const int PreviewLength = 600;

    private readonly Action<string> _open;
    private readonly Action<List<(string Key, string Id)>> _removedMemos;
    private readonly Action<List<(string Key, string Id)>> _removedHighlights;
    private readonly Action<string> _status;
    private List<ScrapPage> _all = new();
    private int _sig;
    private readonly bool _ready;

    /// <param name="open">ページを開く（ページのキー＝URL を受け取る。開いているタブがあればそこへ移る）</param>
    /// <param name="removedMemos">メモを削除したあと、開いているページの表示からも消すために呼ばれる</param>
    /// <param name="removedHighlights">ハイライトを削除したあと、開いているページの表示からも消すために呼ばれる</param>
    /// <param name="status">ブラウザのステータスバーに出す文</param>
    public ScrapbookWindow(Action<string> open,
        Action<List<(string Key, string Id)>> removedMemos,
        Action<List<(string Key, string Id)>> removedHighlights,
        Action<string> status)
    {
        _open = open;
        _removedMemos = removedMemos;
        _removedHighlights = removedHighlights;
        _status = status;
        InitializeComponent(); WindowSizeMemory.Attach(this);
        _ready = true;
        Refresh(null);
        // ブラウザ側でハイライト・メモ・あとで読む が変わったときも、戻ってきたら反映する
        Activated += (_, _) => { if (Signature() != _sig) Refresh(SelectedKeys()); };
    }

    /// <summary>指定したページを選んで、右に書き込みを出す（一覧に無ければ何もしない）</summary>
    public void SelectPage(string key)
    {
        var row = PageList.Items.OfType<PageRow>().FirstOrDefault(r => r.Page.Key == key);
        if (row == null) return;
        PageList.SelectedItems.Clear();
        PageList.SelectedItem = row;
        PageList.ScrollIntoView(row);
    }

    // ───────── 表示 ─────────

    private ScrapOptions Options => new()
    {
        Highlights = ChkHl.IsChecked == true,
        Memos = ChkMemo.IsChecked == true,
        ReadLater = ChkLater.IsChecked == true,
    };

    private static int Signature()
    {
        var h = new HashCode();
        foreach (var e in HighlightStore.All()) { h.Add(e.Key); h.Add(e.Highlight.Id); h.Add(e.Highlight.Color); h.Add(e.Highlight.Text.Length); }
        foreach (var e in MemoStore.All()) { h.Add(e.Key); h.Add(e.Memo.Id); h.Add(e.Memo.Updated); h.Add(e.Memo.Text.Length); }
        foreach (var r in App.ReadingList.Items.ToList()) { h.Add(r.Url); h.Add(r.Read); }
        return h.ToHashCode();
    }

    private HashSet<string> SelectedKeys()
        => PageList.SelectedItems.OfType<PageRow>().Select(r => r.Page.Key).ToHashSet(StringComparer.Ordinal);

    private static Brush MakeBrush(string hex)
    {
        try
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
        catch (Exception ex) { Program.LogIgnored("ScrapbookWindow.MakeBrush", ex); return Brushes.Gray; }
    }

    private static string Preview(string? text)
    {
        var t = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (t.Length == 0) return "(空のメモ)";
        return t.Length > PreviewLength ? t.Substring(0, PreviewLength) + "…" : t;
    }

    /// <summary>元のストアから集め直して、検索・種類の条件を当てる</summary>
    private void Refresh(ISet<string>? keep)
    {
        if (!_ready) return;
        _sig = Signature();
        _all = Scrapbook.Build();
        ApplyFilter(keep);
    }

    private static bool Matches(ScrapPage p, ScrapOptions o, string term)
    {
        bool C(string? s) => s != null && s.Contains(term, StringComparison.OrdinalIgnoreCase);
        if (C(p.Title) || C(p.Key) || C(UrlHelper.ToDisplay(p.Key))) return true;
        if (o.Highlights && p.Highlights.Any(h => C(h.Text))) return true;
        if (o.Memos && p.Memos.Any(m => C(m.Text))) return true;
        return false;
    }

    private void ApplyFilter(ISet<string>? keep)
    {
        if (!_ready) return;
        var o = Options;
        var terms = SearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        var rows = _all
            .Where(p => Scrapbook.HasContent(p, o))
            .Where(p => terms.All(t => Matches(p, o, t)))
            .Select(p => new PageRow
            {
                Page = p,
                Title = p.Title,
                Sub = UrlHelper.ToDisplay(p.Key),
                Hl = o.Highlights && p.Highlights.Count > 0 ? p.Highlights.Count.ToString() : "",
                Memo = o.Memos && p.Memos.Count > 0 ? p.Memos.Count.ToString() : "",
                Later = o.ReadLater && p.ReadLater != null ? (p.ReadLater.Read ? "既読" : "未読") : "",
            })
            .ToList();

        PageList.ItemsSource = rows;
        if (keep != null)
            foreach (var r in rows.Where(r => keep.Contains(r.Page.Key))) PageList.SelectedItems.Add(r);

        int hl = o.Highlights ? rows.Sum(r => r.Page.Highlights.Count) : 0;
        int memo = o.Memos ? rows.Sum(r => r.Page.Memos.Count) : 0;
        int later = o.ReadLater ? rows.Count(r => r.Page.ReadLater != null) : 0;
        var parts = new List<string> { $"{rows.Count} ページ" };
        if (o.Highlights) parts.Add($"ハイライト {hl} 件");
        if (o.Memos) parts.Add($"メモ {memo} 枚");
        if (o.ReadLater) parts.Add($"あとで読む {later} 件");
        _summary = string.Join(" ・ ", parts);
        if (_all.Count == 0)
            _summary = "まだ何もありません（ページの文字を選んでハイライト、ページにメモ、あとで読むに追加すると、ここに集まります）";
        else if (rows.Count == 0)
            _summary = "条件に合うページがありません";

        ShowDetail();
    }

    private string _summary = "";

    /// <summary>右側：1ページだけ選んでいるときは、そのページの書き込みを並べる</summary>
    private void ShowDetail()
    {
        var sel = PageList.SelectedItems.OfType<PageRow>().ToList();
        CountText.Text = _summary + (sel.Count > 0 ? $"　／　{sel.Count} ページを選択中（書き出し・コピーは選んだページだけ）" : "");

        PageHeader.Visibility = sel.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (sel.Count != 1)
        {
            ItemList.ItemsSource = null;
            DetailHint.Text = sel.Count == 0
                ? "左のページを選ぶと、そのページに書き込んだものを表示します。"
                : $"{sel.Count} ページを選択中です。書き出し・Markdownのコピーは、選んだページだけが対象になります。";
            DetailHint.Visibility = Visibility.Visible;
            UpdateButtons();
            return;
        }

        var p = sel[0].Page;
        HeaderTitle.Text = sel[0].Title;
        HeaderUrl.Text = sel[0].Sub;
        var o = Options;
        var items = new List<ItemRow>();

        if (o.ReadLater && p.ReadLater != null)
        {
            var r = p.ReadLater;
            items.Add(new ItemRow
            {
                Page = p, Kind = "あとで読む", IsLater = true,
                Edge = MakeBrush("#8FB2E3"),
                Text = (r.Read ? "既読" : "未読") + "：" + r.Title,
                FullText = r.Url,
                Time = Scrapbook.FormatTime(r.Added),
            });
        }
        if (o.Highlights)
            foreach (var h in p.Highlights)
            {
                var c = HighlightStore.Colors.FirstOrDefault(x => x.Key == h.Color);
                items.Add(new ItemRow
                {
                    Page = p, Kind = "ハイライト", Highlight = h,
                    Text = Preview(h.Text), FullText = h.Text,
                    Time = Scrapbook.FormatTime(h.Created),
                    Back = MakeBrush(c.Back ?? "#FFF176"), Edge = MakeBrush(c.Edge ?? "#D9BE00"),
                });
            }
        if (o.Memos)
            foreach (var m in p.Memos)
            {
                var c = MemoStore.Colors.FirstOrDefault(x => x.Key == m.Color);
                items.Add(new ItemRow
                {
                    Page = p, Kind = "メモ", Memo = m,
                    Text = Preview(m.Text), FullText = m.Text ?? "",
                    Time = Scrapbook.FormatTime(m.Updated),
                    Back = MakeBrush(c.Back ?? "#FFF4B0"), Edge = MakeBrush(c.Edge ?? "#E2C95A"),
                });
            }

        ItemList.ItemsSource = items;
        DetailHint.Text = "このページに、表示する種類の書き込みはありません。";
        DetailHint.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (OpenBtn == null) return;
        bool anyRows = PageList.Items.Count > 0;
        OpenBtn.IsEnabled = PageList.SelectedItems.Count > 0;
        DeleteBtn.IsEnabled = ItemList.SelectedItems.Count > 0;
        CopyBtn.IsEnabled = anyRows;
        ExportBtn.IsEnabled = anyRows;
    }

    // ───────── 操作 ─────────

    private static bool OnRow(ListView list, object source)
        => source is DependencyObject d && ItemsControl.ContainerFromElement(list, d) is ListViewItem;

    // 画面を作っている途中（_ready になる前）にも、チェックボックスなどの変更通知が届くので、そのときは何もしない
    private void Search_Changed(object s, TextChangedEventArgs e) { if (_ready) ApplyFilter(SelectedKeys()); }
    private void Opt_Changed(object s, RoutedEventArgs e) { if (_ready) ApplyFilter(SelectedKeys()); }
    private void Page_SelectionChanged(object s, SelectionChangedEventArgs e) { if (_ready) ShowDetail(); }
    private void Item_SelectionChanged(object s, SelectionChangedEventArgs e) { if (_ready) UpdateButtons(); }

    private void Page_DoubleClick(object s, MouseButtonEventArgs e)
    {
        if (OnRow(PageList, e.OriginalSource) && PageList.SelectedItem is PageRow r) _open(r.Page.Key);
    }

    private void Item_DoubleClick(object s, MouseButtonEventArgs e)
    {
        if (OnRow(ItemList, e.OriginalSource) && ItemList.SelectedItem is ItemRow r) _open(r.Page.Key);
    }

    private void Item_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) { DeleteItems_Click(s, e); e.Handled = true; }
    }

    private void Open_Click(object s, RoutedEventArgs e)
    {
        var sel = PageList.SelectedItems.OfType<PageRow>().ToList();
        if (sel.Count == 0) return;
        if (sel.Count > 5 && !RetroMessage.Show(this, $"{sel.Count} 件のページを、それぞれ開きますか？", "スクラップブック", true)) return;
        foreach (var r in sel) _open(r.Page.Key);   // 一覧は開いたままにして、続けて別のページも開けるようにする
    }

    private void OpenItemPage_Click(object s, RoutedEventArgs e)
    {
        if (ItemList.SelectedItem is ItemRow r) _open(r.Page.Key);
    }

    private void CopyItemText_Click(object s, RoutedEventArgs e)
    {
        var texts = ItemList.SelectedItems.OfType<ItemRow>().Select(r => r.FullText).Where(t => t.Length > 0).ToList();
        if (texts.Count == 0) return;
        TryCopy(string.Join(Environment.NewLine + Environment.NewLine, texts), "選んだ文字をコピーしました");
    }

    private void DeleteItems_Click(object s, RoutedEventArgs e)
    {
        var sel = ItemList.SelectedItems.OfType<ItemRow>().ToList();
        if (sel.Count == 0) return;
        var msg = sel.Count == 1 ? "選択した書き込みを削除しますか？" : $"選択した {sel.Count} 件の書き込みを削除しますか？";
        if (sel.Any(r => r.IsLater)) msg += "\n（「あとで読む」は、リストから外れます）";
        if (!RetroMessage.Show(this, msg, "スクラップブック", true)) return;

        var keep = SelectedKeys();
        var hls = sel.Where(r => r.Highlight != null).Select(r => (r.Page.Key, r.Highlight!.Id)).ToList();
        var memos = sel.Where(r => r.Memo != null).Select(r => (r.Page.Key, r.Memo!.Id)).ToList();
        if (hls.Count > 0) { HighlightStore.Remove(hls); _removedHighlights(hls); }   // 開いているページに引かれたものも消す
        if (memos.Count > 0) { MemoStore.Remove(memos); _removedMemos(memos); }
        foreach (var r in sel.Where(r => r.IsLater)) App.ReadingList.Remove(r.Page.ReadLater?.Url);
        Refresh(keep);
    }

    // ───────── 書き出し ─────────

    /// <summary>書き出し・コピーの対象：選んだページ。選んでいなければ、表示中のすべて</summary>
    private List<ScrapPage> TargetPages()
    {
        var all = PageList.Items.OfType<PageRow>().ToList();
        var sel = PageList.SelectedItems.OfType<PageRow>().ToList();
        return (sel.Count > 0 ? all.Where(r => sel.Contains(r)) : all).Select(r => r.Page).ToList();
    }

    private bool TryCopy(string text, string done)
    {
        try
        {
            Clipboard.SetText(text);
            _status(done);
            return true;
        }
        catch (Exception ex)
        {
            Program.LogIgnored("ScrapbookWindow.TryCopy", ex);
            RetroMessage.Show(this, "クリップボードにコピーできませんでした。しばらくしてからもう一度お試しください。", "スクラップブック");
            return false;
        }
    }

    private void CopyMarkdown_Click(object s, RoutedEventArgs e)
    {
        var pages = TargetPages();
        if (pages.Count == 0) return;
        TryCopy(Scrapbook.ToMarkdown(pages, Options, DateTime.Now), $"Markdown をコピーしました（{pages.Count} ページ）");
    }

    private void Export_Click(object s, RoutedEventArgs e)
    {
        var pages = TargetPages();
        if (pages.Count == 0) return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "スクラップブックの書き出し",
            Filter = "Markdown ファイル (*.md)|*.md|HTML ファイル (*.html)|*.html",
            FileName = "NetCompass-scrapbook-" + DateTime.Now.ToString("yyyyMMdd"),
            DefaultExt = ".md",
            AddExtension = true,
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            bool html = ext == ".html" || ext == ".htm" || (ext != ".md" && ext != ".markdown" && dlg.FilterIndex == 2);
            var text = html
                ? Scrapbook.ToHtml(pages, Options, DateTime.Now)
                : Scrapbook.ToMarkdown(pages, Options, DateTime.Now);
            JsonFile.WriteAtomic(dlg.FileName, text);   // 一時ファイル経由（失敗しても、元のファイルを壊さない）
            _status($"スクラップブックを書き出しました（{pages.Count} ページ）");
        }
        catch (Exception ex)
        {
            RetroMessage.Show(this, "書き出しに失敗しました。\n" + ex.Message, "スクラップブックの書き出し");
        }
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
