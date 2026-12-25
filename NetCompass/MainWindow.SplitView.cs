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
    // ───────────── 分割表示（1つのウィンドウに2つのページを並べる） ─────────────
    private BrowserTab? _splitA, _splitB;     // A = 左 / 上、B = 右 / 下
    private bool _splitStacked;               // true = 上下、false = 左右
    private GridSplitter? _splitter;
    private BrowserTab? _laidA, _laidB;
    private bool _laidStacked;
    private (BrowserTab Tab, int Zone, BrowserTab? Base)? _pendingSplit;

    private bool InSplit(BrowserTab t) => _splitA != null && _splitB != null && (t == _splitA || t == _splitB);
    private bool ShouldShow(BrowserTab t) => _splitA != null && _current != null && InSplit(_current) ? InSplit(t) : t == _current;

    /// <summary>表示するタブの WebView2 を、単独表示または分割表示の配置にする</summary>
    private void ApplyLayout()
    {
        ApplyLayoutCore();
        UpdateTabResourceState();   // 表示するタブは通常メモリ・一時停止を解除、裏のタブは低メモリ（MainWindow.Suspend.cs）
    }

    private void ApplyLayoutCore()
    {
        foreach (var t in _tabs) t.IsInSplit = InSplit(t);
        UpdateSyncScroll();
        bool split = _splitA != null && _splitB != null && _current != null && InSplit(_current);
        // 同じ組み合わせ・向きのままなら、配置（境界線の位置）は作り直さない（表示するページの切り替えだけ）
        if (split && _splitter != null && _laidA == _splitA && _laidB == _splitB && _laidStacked == _splitStacked)
        {
            foreach (var t in _tabs) t.WebView.Visibility = InSplit(t) ? Visibility.Visible : Visibility.Collapsed;
            return;   // GotFocus の購読もそのまま残っている
        }
        ContentHost.ColumnDefinitions.Clear();
        ContentHost.RowDefinitions.Clear();
        if (_splitter != null) { ContentHost.Children.Remove(_splitter); _splitter = null; }
        foreach (var t in _tabs)
        {
            var wv = t.WebView;
            Grid.SetColumn(wv, 0); Grid.SetRow(wv, 0);
            Grid.SetColumnSpan(wv, 1); Grid.SetRowSpan(wv, 1);
            wv.GotFocus -= SplitPane_GotFocus;
            wv.Visibility = (split ? InSplit(t) : t == _current) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!split) return;

        var gap = new GridLength(5);
        var sp = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ShowsPreview = false,
        };
        sp.SetResourceReference(Control.BackgroundProperty, "BandEdgeBrush");   // 分割バーの色もテーマに追従
        if (!_splitStacked)
        {
            ContentHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 1 });
            ContentHost.ColumnDefinitions.Add(new ColumnDefinition { Width = gap });
            ContentHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 1 });
            Grid.SetColumn(_splitA!.WebView, 0);
            Grid.SetColumn(_splitB!.WebView, 2);
            Grid.SetColumn(sp, 1);
            sp.ResizeDirection = GridResizeDirection.Columns;
        }
        else
        {
            ContentHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 1 });
            ContentHost.RowDefinitions.Add(new RowDefinition { Height = gap });
            ContentHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 1 });
            Grid.SetRow(_splitA!.WebView, 0);
            Grid.SetRow(_splitB!.WebView, 2);
            Grid.SetRow(sp, 1);
            sp.ResizeDirection = GridResizeDirection.Rows;
        }
        sp.DragDelta += Splitter_DragDelta;
        sp.DragCompleted += Splitter_DragCompleted;
        _splitter = sp;
        _laidA = _splitA; _laidB = _splitB; _laidStacked = _splitStacked;
        ContentHost.Children.Add(sp);
        // 反対側のページをクリックしたら、そちらを操作対象（アドレス欄などの対象）にする
        _splitA!.WebView.GotFocus += SplitPane_GotFocus;
        _splitB!.WebView.GotFocus += SplitPane_GotFocus;
    }

    private void SplitPane_GotFocus(object sender, RoutedEventArgs e)
    {
        var t = _tabs.FirstOrDefault(x => ReferenceEquals(x.WebView, sender));
        if (t != null && t != _current && InSplit(t)) Select(t);
    }

    /// <summary>zone: 0=左 1=右 2=上 3=下 に dragged を置き、いま見ているタブ（または相手）と並べる</summary>
    private void SplitWith(BrowserTab dragged, int zone, BrowserTab? preferred = null, bool keepDraggedPosition = false)
    {
        // 並べる相手: ①ドラッグ前に見ていたタブ ②いま見ているタブ ③すでに組になっている相手 ④最後に見ていたタブ（先頭のタブではない）
        BrowserTab? other = null;
        if (preferred != null && preferred != dragged && _tabs.Contains(preferred)) other = preferred;
        else if (_current != null && _current != dragged) other = _current;
        else if (InSplit(dragged)) other = dragged == _splitA ? _splitB : _splitA;
        else other = _tabs.Where(t => t != dragged).OrderByDescending(t => t.LastActive).FirstOrDefault();
        if (other == null || other == dragged) { StatusText.Text = "分割するには、タブが2つ以上必要です"; return; }

        bool first = zone == 0 || zone == 2;
        _splitStacked = zone >= 2;
        _splitA = first ? dragged : other;
        _splitB = first ? other : dragged;
        // 組のタブは隣り合わせに並べる
        int ia = _tabs.IndexOf(_splitA), ib = _tabs.IndexOf(_splitB);
        if (ia >= 0 && ib >= 0 && ib != ia + 1)
        {
            // ドラッグで分割するときは、掴んだタブを動かさず、相手を隣へ寄せる
            // ピン留めやタブグループの都合で隣に置けないときは、寄せない（後の整理で、掴んだタブの位置がずれるため）
            if (!keepDraggedPosition || CanSitBeside(dragged, other, before: dragged == _splitB))
            {
                if (keepDraggedPosition && dragged == _splitB) _tabs.Move(ia, ia < ib ? ib - 1 : ib);
                else _tabs.Move(ib, ib < ia ? ia : ia + 1);
            }
        }
        NormalizePinnedOrder();
        NormalizeGroupOrder();
        RefreshGroups();
        if (other.IsSleeping) _ = WakeAsync(other);
        Select(dragged);
        ApplyLayout();   // 同じタブを選び直したときも、配置は必ずやり直す
        StatusText.Text = _splitStacked ? "上下に分割表示しています" : "左右に分割表示しています";
    }

    /// <summary>other だけを動かして dragged の左（before）か右へ置いても、並びの整理で崩れないか</summary>
    private bool CanSitBeside(BrowserTab dragged, BrowserTab other, bool before)
    {
        if (dragged.IsPinned != other.IsPinned) return false;
        if (other.Group != null) return other.Group == dragged.Group;
        if (dragged.Group == null) return true;
        // グループの中には割り込めないので、掴んだタブがグループの端にあるときだけ
        var rest = _tabs.Where(t => t != other).ToList();
        int n = rest.IndexOf(dragged) + (before ? -1 : 1);
        return n < 0 || n >= rest.Count || rest[n].Group != dragged.Group;
    }

    /// <summary>分割表示を解除する。keep を渡すと、解除後はそのタブを表示する（端まで畳んだときに、残った側を見せるため）</summary>
    private void ExitSplit(BrowserTab? keep = null)
    {
        if (_splitA == null) { StatusText.Text = "分割表示はしていません"; return; }
        _splitA = _splitB = null;
        if (keep != null && keep != _current && _tabs.Contains(keep)) Select(keep);   // Select の中で配置もやり直す
        else ApplyLayout();
        if (_current != null) FocusPage(_current);
        StatusText.Text = "分割表示を解除しました";
    }

    // ───────────── 境界線を端までドラッグしたら分割表示を解除 ─────────────
    private const double SplitExitEdge = 40;   // この幅（高さ）より小さくなるまで寄せたら「端まで行った」とみなす（DIP）
    private bool _splitEdgeHint;

    private bool SplitPaneSizes(out double a, out double b)
    {
        a = b = double.MaxValue;
        if (!_splitStacked && ContentHost.ColumnDefinitions.Count >= 3)
        { a = ContentHost.ColumnDefinitions[0].ActualWidth; b = ContentHost.ColumnDefinitions[2].ActualWidth; return true; }
        if (_splitStacked && ContentHost.RowDefinitions.Count >= 3)
        { a = ContentHost.RowDefinitions[0].ActualHeight; b = ContentHost.RowDefinitions[2].ActualHeight; return true; }
        return false;
    }

    private void Splitter_DragDelta(object s, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        if (!SplitPaneSizes(out var a, out var b)) return;
        bool edge = a < SplitExitEdge || b < SplitExitEdge;
        if (edge == _splitEdgeHint) return;
        _splitEdgeHint = edge;
        StatusText.Text = edge ? "端まで動かしました。ここで離すと分割表示を解除します" : "完了";
    }

    private void Splitter_DragCompleted(object s, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _splitEdgeHint = false;
        if (_splitA == null || _splitB == null || !SplitPaneSizes(out var a, out var b)) return;
        if (a >= SplitExitEdge && b >= SplitExitEdge) return;
        ExitSplit(a < SplitExitEdge ? _splitB : _splitA);   // 畳まれた側ではなく、残った側のページを表示する
    }

    /// <summary>タブごとの、最後に撮れたページの画像（読み込み中などで撮れないときに使う）</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<BrowserTab, Tuple<string, BitmapSource>> _lastPageShots = new();

    /// <summary>いま表示しているページの、前に撮った画像を、いまの位置と大きさで返す</summary>
    private List<(Point Pos, Size Size, BitmapSource Img)> LastVisiblePageShots()
    {
        var list = new List<(Point, Size, BitmapSource)>();
        foreach (var t in _tabs)
        {
            var wv = t.WebView;
            if (wv.Visibility == Visibility.Visible && wv.ActualWidth >= 1 && wv.ActualHeight >= 1 && _lastPageShots.TryGetValue(t, out var shot) && shot.Item1 == wv.CoreWebView2?.Source)
                list.Add((wv.TranslatePoint(new Point(0, 0), ContentHost), new Size(wv.ActualWidth, wv.ActualHeight), shot.Item2));
        }
        return list;
    }

    /// <summary>いま表示しているページ（分割中は2つ）の画像を撮る。ドラッグ中は WebView2 を隠すので、その代わりに見せる</summary>
    private async Task<List<(Point Pos, Size Size, BitmapSource Img)>> CaptureVisiblePagesAsync()
    {
        var list = new List<(Point, Size, BitmapSource)>();
        foreach (var t in _tabs.ToList())
        {
            var wv = t.WebView;
            try
            {
                if (t.IsSleeping || wv.Visibility != Visibility.Visible || wv.CoreWebView2 == null || wv.ActualWidth < 1 || wv.ActualHeight < 1) continue;
                var ms = new MemoryStream();   // 時間切れのときは、書き込み中に閉じないよう破棄しない
                var url = wv.CoreWebView2.Source;   // 撮った時点のページ
                var cap = wv.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
                if (await Task.WhenAny(cap, Task.Delay(1000)) != cap) continue;
                await cap;
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                _lastPageShots.AddOrUpdate(t, Tuple.Create(url, bmp as BitmapSource));
                list.Add((wv.TranslatePoint(new Point(0, 0), ContentHost), new Size(wv.ActualWidth, wv.ActualHeight), bmp));
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.CaptureVisiblePagesAsync", ex); }
        }
        return list;
    }

    private void BeginSplitDrag(List<(Point Pos, Size Size, BitmapSource Img)>? pages = null)
    {
        if (_tabs.Count < 2) return;
        _pendingSplit = null;
        // ページの画像を、元の位置に並べる（画像が無いときは、無地にする）
        SplitDropSnap.Children.Clear();
        bool hasPages = pages is { Count: > 0 };
        if (hasPages)
        {
            foreach (var p in pages!)
            {
                var img = new Image { Source = p.Img, Width = p.Size.Width, Height = p.Size.Height, Stretch = System.Windows.Media.Stretch.Fill, IsHitTestVisible = false };
                Canvas.SetLeft(img, p.Pos.X);
                Canvas.SetTop(img, p.Pos.Y);
                SplitDropSnap.Children.Add(img);
            }
            var dim = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1A, 0, 0, 0));
            dim.Freeze();
            SplitDropOverlay.Background = dim;   // 画面を見せつつ、ドロップを受け取れるよう塗りは残す
        }
        else SplitDropOverlay.SetResourceReference(Panel.BackgroundProperty, "C_E6F1F3F6");
        // WebView2 は WPF の部品より手前に描かれ、ドロップも受け取れないので、ドラッグ中だけ隠す
        foreach (var t in _tabs) t.WebView.Visibility = Visibility.Collapsed;
        SplitDropHint.Visibility = Visibility.Collapsed;
        SplitDropOverlay.Visibility = Visibility.Visible;
        // DoDragDrop の中では画面の更新が止まるので、ここで先に配置を確定させる。
        // （しないと、WebView2 がまだ手前に残り、覆いも大きさ 0 のままで、ドロップ先として認識されない）
        SplitDropOverlay.UpdateLayout();
    }

    private void EndSplitDrag()
    {
        bool wasOn = SplitDropOverlay.Visibility == Visibility.Visible;
        SplitDropOverlay.Visibility = Visibility.Collapsed;
        SplitDropSnap.Children.Clear();
        if (!wasOn) return;
        var pending = _pendingSplit;
        _pendingSplit = null;
        if (pending is { } p && _tabs.Contains(p.Tab)) SplitWith(p.Tab, p.Zone, p.Base, keepDraggedPosition: true);
        else ApplyLayout();
    }

    /// <summary>ポインタが4辺のどれに近いか（対角線で4分割）: 0=左 1=右 2=上 3=下</summary>
    private int SplitZoneAt(Point p, FrameworkElement? area = null)
    {
        area ??= SplitDropOverlay;
        double w = Math.Max(1, area.ActualWidth), h = Math.Max(1, area.ActualHeight);
        double nx = p.X / w, ny = p.Y / h;
        bool belowMain = ny > nx, belowAnti = ny > 1 - nx;
        if (belowMain && belowAnti) return 3;
        if (!belowMain && !belowAnti) return 2;
        return belowMain ? 0 : 1;
    }

    private void SplitDrop_Over(object s, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent("NetCompass.Tab")) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        int z = SplitZoneAt(e.GetPosition(SplitDropOverlay));
        SplitDropHint.HorizontalAlignment = z == 0 ? HorizontalAlignment.Left : z == 1 ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        SplitDropHint.VerticalAlignment = z == 2 ? VerticalAlignment.Top : z == 3 ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        SplitDropHint.Width = z < 2 ? SplitDropOverlay.ActualWidth / 2 : double.NaN;
        SplitDropHint.Height = z >= 2 ? SplitDropOverlay.ActualHeight / 2 : double.NaN;
        SplitDropHint.Visibility = Visibility.Visible;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void SplitDrop_Leave(object s, DragEventArgs e) => SplitDropHint.Visibility = Visibility.Collapsed;

    private void SplitDrop_Drop(object s, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("NetCompass.Tab") && e.Data.GetData("NetCompass.Tab") is BrowserTab t)
            _pendingSplit = (t, SplitZoneAt(e.GetPosition(SplitDropOverlay)), _tabBeforeDrag);   // 実際の分割は、ドラッグが終わってから行う
        e.Handled = true;
    }

    private void TabSplitRight_Click(object s, RoutedEventArgs e) { var t = TabFromMenu(s); if (t != null) SplitWith(t, 1); }
    private void TabSplitBottom_Click(object s, RoutedEventArgs e) { var t = TabFromMenu(s); if (t != null) SplitWith(t, 3); }
    private void SplitClose_Click(object s, RoutedEventArgs e) => ExitSplit();
    // 表示メニュー: いまのタブを左 / 上に置き、右隣（なければ左隣）のタブと並べる
    private void SplitMenuRight_Click(object s, RoutedEventArgs e) => SplitFromCurrent(false);
    private void SplitMenuBottom_Click(object s, RoutedEventArgs e) => SplitFromCurrent(true);
    private void SplitFromCurrent(bool stacked)
    {
        var cur = _current;
        if (cur == null || _tabs.Count < 2) { StatusText.Text = "分割するには、タブが2つ以上必要です"; return; }
        BrowserTab partner;
        bool curFirst;
        if (InSplit(cur)) { curFirst = cur == _splitA; partner = curFirst ? _splitB! : _splitA!; }
        else
        {
            int i = _tabs.IndexOf(cur);
            curFirst = i + 1 < _tabs.Count;
            partner = curFirst ? _tabs[i + 1] : _tabs[i - 1];
        }
        SplitWith(partner, stacked ? (curFirst ? 3 : 2) : (curFirst ? 1 : 0));
        Select(cur);   // 操作対象は、いま見ていたタブのまま
    }

    private BrowserTab? _tabBeforeDrag;   // タブを押す直前に表示していたタブ（押した時点でそのタブが選ばれてしまうため）

    private void TabDrag_Down(object s, MouseButtonEventArgs e)
    {
        _tabDragTab = null;
        _tabBeforeDrag = _current;
        if (IsInButton(e.OriginalSource as DependencyObject) || IsInGroupChip(e.OriginalSource as DependencyObject)) return;
        if (((FrameworkElement)s).DataContext is BrowserTab tab)
        {
            _tabDragTab = tab;
            _tabDragStart = e.GetPosition(null);
            _tabDragReleasedAt = null;
            // 速く動かしてタブの外へ出ても、ドラッグの開始を取りこぼさないようにする
            if (e.OriginalSource is not FrameworkElement { Name: "SpeakerIcon" }) ((UIElement)s).CaptureMouse();
        }
    }

    private void TabDrag_Up(object s, MouseButtonEventArgs e)
    {
        _tabDragTab = null;
        if (TearCursorPos(out var p)) _tabDragReleasedAt = p;   // ドラッグの準備中に離したときは、この位置で判定する
        ((UIElement)s).ReleaseMouseCapture();
    }

    private TearPoint? _tabDragReleasedAt;

    /// <summary>ドラッグの準備中に離したとき（素早いドラッグ）：離した位置に応じて、別のウィンドウへの移動・並べ替え・分割をする</summary>
    private void DropReleasedTab(BrowserTab tab, BrowserTab? before)
    {
        TearPoint p;
        if (_tabDragReleasedAt is { } released) p = released;
        else if (!TearCursorPos(out p)) return;
        if (!_tabs.Contains(tab)) return;
        if (OtherWindowAt(p) != null || !IsInThisWindow(p)) { DropTabOutside(tab, before, p); return; }

        var screen = new Point(p.X, p.Y);
        var at = TabBarGrid.PointFromScreen(screen);
        if (at.Y < TabBarGrid.ActualHeight)   // タブ欄と、その上（ツールバーなど）
        {
            if (at.Y < 0 && TabSlot(tab) is { } own) at.Y = own.Area.Top + 1;
            CommitTabDrop(tab, FindDropSlot(at));
            return;
        }
        var page = ContentHost.PointFromScreen(screen);
        if (_tabs.Count >= 2 && new Rect(0, 0, ContentHost.ActualWidth, ContentHost.ActualHeight).Contains(page))
            SplitWith(tab, SplitZoneAt(page, ContentHost), before, keepDraggedPosition: true);
    }

    private void TabDrag_Move(object s, MouseEventArgs e) => AsyncHandler.Run(async () =>
    {
        if (e.LeftButton != MouseButtonState.Pressed || _tabDragTab == null) return;
        var p = e.GetPosition(null);
        if (Math.Abs(p.X - _tabDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(p.Y - _tabDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var tab = _tabDragTab;
        _tabDragTab = null;
        List<(Point Pos, Size Size, BitmapSource Img)>? pages = null;
        try
        {
            // 長くは待たない（待たせると、掴み損ねたように感じるため）。間に合わなければ、前に撮った画像を使う
            var capture = CaptureVisiblePagesAsync();
            if (await Task.WhenAny(capture, Task.Delay(120)) == capture) pages = await capture;
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.TabDrag_Move", ex); }
        ((UIElement)s).ReleaseMouseCapture();
        // 画像を撮っている間に離した（素早いドラッグ）
        if (Mouse.LeftButton != MouseButtonState.Pressed) { DropReleasedTab(tab, _tabBeforeDrag); return; }
        if (pages is not { Count: > 0 }) pages = LastVisiblePageShots();
        BeginSplitDrag(pages);
        var before = _tabBeforeDrag;
        bool released = false;   // Esc や右ボタンでの中止ではなく、左ボタンを離して終わった
        var source = (UIElement)s;
        QueryContinueDragEventHandler onContinue = (_, q) =>
        {
            if (!q.EscapePressed && !q.KeyStates.HasFlag(DragDropKeyStates.LeftMouseButton)) released = true;
        };
        GiveFeedbackEventHandler onFeedback = (_, f) => TabDrag_Feedback(tab, f);
        source.QueryContinueDrag += onContinue;
        source.GiveFeedback += onFeedback;
        bool releasedEarly = false;   // ドラッグを始める前に離した
        try
        {
            // 覆いを描き終えてから開始する（WebView2 の隠れ具合・覆いの当たり判定を確実にするため）
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            if (Mouse.LeftButton != MouseButtonState.Pressed) releasedEarly = true;
            else DragDrop.DoDragDrop((DependencyObject)s, new DataObject("NetCompass.Tab", tab), DragDropEffects.Move);
        }
        finally
        {
            source.QueryContinueDrag -= onContinue;
            source.GiveFeedback -= onFeedback;
            // タブ欄の外（ツールバーやページ側）で離したときや、ドロップが届かなかったときは、ここで目印のとおりに移す。
            // 分割表示にする場合も、先に並べ替えてから分割する
            if (released && _dropPlan is { } plan && plan.Moving == tab) CommitTabDrop(tab, plan.Slot);
            EndSplitDrag();
            foreach (var w in Application.Current.Windows.OfType<MainWindow>()) w.ClearDropPreview();
        }
        // ウィンドウの外で離したときは、下にあるウィンドウへ移すか、新しいウィンドウにする（中で離したときは、分割や並べ替えのまま）
        if (releasedEarly) DropReleasedTab(tab, before);   // 覆いを片付けてから
        else if (released) DropTabOutside(tab, before);
    }, "MainWindow.TabDrag_Move");

    private void TabDrag_Over(object s, DragEventArgs e) => TabBar_DragOver(s, e);

    private void TabDrag_Drop(object s, DragEventArgs e) => TabBar_Drop(s, e);

    /// <summary>並べ替えのあと、分割表示の組を隣り合わせに戻す（動かしたのが組の片方なら、相手がついていく）</summary>
    private void KeepSplitAdjacent(BrowserTab moved)
    {
        if (_splitA == null || _splitB == null || _splitA.IsPinned != _splitB.IsPinned) return;
        int ia = _tabs.IndexOf(_splitA), ib = _tabs.IndexOf(_splitB);
        if (ia < 0 || ib < 0 || ib == ia + 1) return;
        if (moved == _splitB) _tabs.Move(ia, ia < ib ? ib - 1 : ib);
        else _tabs.Move(ib, ib < ia ? ia : ia + 1);
        NormalizePinnedOrder();
        NormalizeGroupOrder();
        RefreshGroups();
    }

    /// <summary>moving を、target の右（after）か左へ並べ替える</summary>
    private void MoveTabBeside(BrowserTab moving, BrowserTab target, bool after)
    {
        int from = _tabs.IndexOf(moving), to = _tabs.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return;
        int insertBefore = after ? to + 1 : to;
        if (after && target.Group is { Collapsed: true } cg)
        {
            while (insertBefore < _tabs.Count && _tabs[insertBefore].Group == cg) insertBefore++;
        }
        int newIndex = from < insertBefore ? insertBefore - 1 : insertBefore;
        if (newIndex != from) _tabs.Move(from, newIndex);
        AdoptTargetGroup(moving, target);
        KeepSplitAdjacent(moving);
        SaveSession();
    }

    // タブの無い所（右側の余白など）に落としたときは、列の末尾へ
    private void TabBar_DragOver(object s, DragEventArgs e)
    {
        bool ok = false;
        if (e.Data.GetData("NetCompass.Tab") is BrowserTab moving) ok = ShowDropPreview(moving, e.GetPosition(TabBarGrid));
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void TabBar_Drop(object s, DragEventArgs e)
    {
        if (e.Data.GetData("NetCompass.Tab") is not BrowserTab moving) return;
        e.Handled = true;
        // 目印を出していれば、そのとおりに移す（よけたタブの位置で、判定がずれないように）
        var slot = _dropPlan is { } plan && plan.Moving == moving ? plan.Slot : FindDropSlot(e.GetPosition(TabBarGrid));
        ClearDropPreview();
        CommitTabDrop(moving, slot);
    }

    /// <summary>ドラッグしたタブを、slot の位置へ並べ替える（null は列の末尾）</summary>
    private void CommitTabDrop(BrowserTab moving, (BrowserTab Target, bool After)? drop)
    {
        int from = _tabs.IndexOf(moving);
        if (from < 0) return;   // 別のウィンドウのタブは、ドラッグ元が移す
        // タブの上で離したとき：右半分なら右側へ、左半分なら左側へ入れる（ピン留めは左端の列の中だけで動かせる）
        if (drop is { } slot)
        {
            if (moving.IsPinned == slot.Target.IsPinned) MoveTabBeside(moving, slot.Target, slot.After);
            return;
        }
        // タブの無い所（右側の余白など）に落としたときは、列の末尾へ
        int to = moving.IsPinned ? PinnedCount - 1 : _tabs.Count - 1;
        if (from != to) _tabs.Move(from, to);
        if (!moving.IsPinned) { moving.Group = null; RefreshGroups(); }
        KeepSplitAdjacent(moving);
        SaveSession();
    }

    private void TabReload_Click(object s, RoutedEventArgs e)
        => ReloadTab(TabFromMenu(s));

    private void TabDuplicate_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        var src = tab == null ? null : TabUrl(tab);
        if (!string.IsNullOrEmpty(src)) _ = AddTabAsync(src, group: tab!.IsPinned ? null : tab.Group);
    }

    private void TabSleep_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        try
        {
            var tab = TabFromMenu(s);
            if (tab == null) return;
            if (tab.IsSleeping) { StatusText.Text = "このタブはすでに休止しています"; return; }
            StatusText.Text = await TrySleepAsync(tab, auto: false)
                ? "タブを休止しました（選ぶと読み込み直します）"
                : "このタブは休止できません（表示中・準備中・ダウンロード中・開いた元と繋がっているタブなど）";
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.TabSleep_Click", ex); StatusText.Text = "タブを休止できませんでした"; }
    }, "MainWindow.TabSleep_Click");

    private void TabSleepOthers_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        try
        {
            var tab = TabFromMenu(s);
            if (tab == null) return;
            int n = 0;
            foreach (var t in _tabs.Where(t => t != tab).ToList())
            {
                if (_windowClosed) return;   // 待っている間に閉じられたウィンドウのタブは触らない
                try { if (await TrySleepAsync(t, auto: false)) n++; }
                catch (Exception ex) { Program.LogIgnored("MainWindow.TabSleepOthers_Click", ex); }
            }
            if (_windowClosed) return;
            StatusText.Text = n > 0 ? $"{n} 個のタブを休止しました" : "休止できるタブはありませんでした";
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.TabSleepOthers_Click", ex); }
    }, "MainWindow.TabSleepOthers_Click");

    private static string? TabHost(BrowserTab tab)
    {
        var url = TabUrl(tab);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;
    }

    private void TabSelectSameSite_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab == null) return;
        var host = TabHost(tab);
        if (host == null) { StatusText.Text = "このタブのアドレスからサイトを判定できません"; return; }

        Select(tab);   // 右クリックしたタブを現在のタブにし、以前の一括選択は解除する
        int count = 0;
        foreach (var t in _tabs)
        {
            // ホスト名だけを完全一致で比べる。www. を外したり、親ドメインにまとめたりしない
            t.IsMultiSelected = string.Equals(TabHost(t), host, StringComparison.OrdinalIgnoreCase);
            if (t.IsMultiSelected) count++;
        }
        StatusText.Text = $"同じサイトのタブを {count} 個選択しました（{host}）";
    }

    private void TabCloseMenu_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab != null) CloseTab(tab);
    }

    private void TabCloseOthers_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab == null) return;
        SnapshotBeforeBulkClose(_tabs.Count - 1);
        foreach (var t in _tabs.Where(t => t != tab).ToList()) CloseTab(t);
        if (_tabs.Contains(tab)) Select(tab);
    }

    private void TabCloseLeft_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab == null) return;
        int i = _tabs.IndexOf(tab);
        if (i <= 0) return;
        SnapshotBeforeBulkClose(i);
        foreach (var t in _tabs.Take(i).ToList()) CloseTab(t);   // ピン留め・保護したタブは閉じない
    }

    private void TabCloseRight_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab == null) return;
        int i = _tabs.IndexOf(tab);
        SnapshotBeforeBulkClose(_tabs.Count - i - 1);
        foreach (var t in _tabs.Skip(i + 1).ToList()) CloseTab(t);
    }

    private void Tab_AnyMouseDown(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && ((FrameworkElement)s).DataContext is BrowserTab tab)
        {
            if (App.Settings.Data.MiddleWheelTabSwitch) _middleCloseTab = tab;   // 離したときに閉じる（MiddleWheel_MouseUp）
            else CloseTab(tab);
            e.Handled = true;
        }
    }

    private void TabBar_MouseDown(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2 && ReferenceEquals(e.OriginalSource, s))
            NewTab_Click(s, e);
    }

    private void SwitchTab(int delta)
    {
        if (_current == null || _tabs.Count < 2) return;
        int n = _tabs.Count, i = _tabs.IndexOf(_current);
        for (int k = 0; k < n; k++) { i = (i + delta + n) % n; if (_tabs[i].Group is not { Collapsed: true }) break; }   // 折りたたまれたグループのタブは飛ばす
        Select(_tabs[i]);
    }
}
