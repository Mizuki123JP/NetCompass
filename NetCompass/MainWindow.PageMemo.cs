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
    // ───────── ページに貼るメモ ─────────

    /// <summary>メモを使えるページならその保存キー。Stealth・ポータル・http(s) 以外は null</summary>
    private string? MemoKeyFor(BrowserTab tab, CoreWebView2 core) =>
        IsStealth || tab.ShowingPortal ? null : MemoStore.PageKey(core.PageUrl());

    /// <summary>保存済みのメモをページに表示する（メモが無いページでも、右クリック位置を覚えるために仕組みだけ入れる）</summary>
    private void ApplyMemos(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            if (tab.WebView.CoreWebView2 != core) return;
            var key = MemoKeyFor(tab, core);
            if (key == null) return;
            // メモが1枚も無く、まだ仕組みも入れていないページには、何も注入しない（右クリックでメニューを出すとき・メモを貼るときに入れる）
            if (!tab.MemoLive && MemoStore.Count(key) == 0) return;
            tab.MemoLive = true;
            _ = IsoWorld.EvalAsync(core, MemoScript.Apply(key, MemoStore.Get(key)));
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.PageMemo.ApplyMemos", ignoredEx1); }
    }

    /// <summary>メモの仕組みをまだ入れていないページに入れる（右クリックの位置を覚えさせるため、メニューを出す前に呼ぶ）</summary>
    private void EnsureMemoLive(BrowserTab tab, CoreWebView2 core, System.Drawing.Point? loc = null)
    {
        if (tab.MemoLive) return;
        var key = MemoKeyFor(tab, core);
        if (key == null) return;
        tab.MemoLive = true;
        // ページ側の contextmenu イベントは、この注入より前に終わっている。右クリックした位置は、ここで教える
        // （位置は WebView2 の座標。CSS ピクセルへは devicePixelRatio で直し、スクロール量を足す）
        string pos = loc is { } p
            ? "(function(){var M=window.__ncMemo;if(!M)return;var r=window.devicePixelRatio||1;"
              + "M.cx=" + p.X.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/r+window.scrollX;"
              + "M.cy=" + p.Y.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/r+window.scrollY;M.ct=Date.now();})();"
            : "";
        try { _ = IsoWorld.EvalAsync(core, MemoScript.Apply(key, MemoStore.Get(key)) + pos); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.PageMemo.EnsureMemoLive", ex); }
    }

    private void AddMemo(BrowserTab tab, CoreWebView2 core, bool center, System.Windows.Point? at = null)
    {
        var key = MemoKeyFor(tab, core);
        if (key == null)
        {
            StatusText.Text = IsStealth ? "Stealth ウィンドウではメモを使えません" : "このページにはメモを貼れません";
            return;
        }
        if (MemoStore.Count(key) >= 100) { StatusText.Text = "1つのページに貼れるメモは100枚までです"; return; }
        // メニューが閉じてフォーカスが戻ってから、ページにフォーカスを移して入力できるようにする
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (tab.WebView.CoreWebView2 != core) return;
            tab.WebView.Focus();
            tab.MemoLive = true;
            _ = IsoWorld.EvalAsync(core, MemoScript.Apply(key, MemoStore.Get(key))
                + (at is { } pt ? MemoScript.AddAt(pt.X, pt.Y) : MemoScript.Add(center)));
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ClearMemos(BrowserTab tab, CoreWebView2 core)
    {
        var key = MemoKeyFor(tab, core);
        if (key == null || MemoStore.Count(key) == 0) { StatusText.Text = "このページにメモはありません"; return; }
        if (!RetroMessage.Show(this, "このページのメモをすべて削除しますか？", "メモ", true)) return;
        MemoStore.Clear(key);
        _ = IsoWorld.EvalAsync(core, MemoScript.Command(null, "delAll"));
        StatusText.Text = "このページのメモを削除しました";
    }

    /// <summary>メモを右クリックしたときのメニュー（編集・色・文字サイズ・折りたたみ・削除など）</summary>
    private void ShowMemoMenu(BrowserTab tab, CoreWebView2 core, System.Text.Json.JsonElement root)
    {
        var id = root.GetProperty("id").GetString() ?? "";
        if (id.Length == 0 || id.Length > 40) return;
        var color = root.TryGetProperty("color", out var c) ? c.GetString() : null;
        int font = root.TryGetProperty("font", out var f) && f.ValueKind == System.Text.Json.JsonValueKind.Number && f.TryGetInt32(out var fi) ? fi : 14;
        bool collapsed = root.TryGetProperty("collapsed", out var cl) && cl.ValueKind == System.Text.Json.JsonValueKind.True;

        void Cmd(string name, string? value = null)
        {
            if (tab.WebView.CoreWebView2 != core) return;
            _ = IsoWorld.EvalAsync(core, MemoScript.Command(id, name, value));
        }

        var cm = new ContextMenu
        {
            Style = (Style)FindResource("NcContextMenu"),
            Placement = PlacementMode.MousePoint,
            PlacementTarget = this,
        };
        void Add(object header, Action act, bool check = false)
        {
            var mi = new MenuItem { Header = header, IsChecked = check };
            mi.Click += (_, _) => act();
            cm.Items.Add(mi);
        }

        Add("編集", () => Dispatcher.BeginInvoke(new Action(() =>
        {
            tab.WebView.Focus();
            Cmd("edit");
        }), System.Windows.Threading.DispatcherPriority.Input));
        Add(collapsed ? "開く" : "折りたたむ", () => Cmd("collapse"));
        Add("最前面へ移動", () => Cmd("front"));
        Add("複製", () => Cmd("dup"));
        cm.Items.Add(new Separator());
        foreach (var col in MemoStore.Colors)
        {
            var k = col.Key;
            Add(MemoSwatch(col.Back, col.Edge, col.Name), () => Cmd("color", k), col.Key == color);
        }
        cm.Items.Add(new Separator());
        foreach (var fs in MemoStore.FontSizes)
        {
            var size = fs.Size.ToString();
            Add("文字サイズ: " + fs.Name, () => Cmd("font", size), fs.Size == font);
        }
        cm.Items.Add(new Separator());
        Add("このメモを削除", () => Cmd("del"));
        Add("このページのメモをすべて削除", () => ClearMemos(tab, core));

        cm.IsOpen = true;
    }

    private static object MemoSwatch(string back, string edge, string name)
    {
        static System.Windows.Media.SolidColorBrush Brush(string hex) =>
            new((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new Border
        {
            Width = 14, Height = 14, Margin = new Thickness(0, 0, 8, 0),
            Background = Brush(back), BorderBrush = Brush(edge), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        });
        sp.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private void MemoAdd_Click(object s, RoutedEventArgs e)
    {
        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null) return;
        AddMemo(tab, core, true);
    }

    /// <summary>Alt+M：マウスカーソルの位置にメモを貼る（カーソルがページの外なら、表示中の範囲の中ほど）</summary>
    private void MemoAddAtCursor()
    {
        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null) return;
        System.Windows.Point? at = null;
        try
        {
            var p = Mouse.GetPosition(tab.WebView);   // WebView の左上からの位置（DIP）
            if (p.X >= 0 && p.Y >= 0 && p.X < tab.WebView.ActualWidth && p.Y < tab.WebView.ActualHeight)
            {
                double zoom = tab.WebView.ZoomFactor > 0 ? tab.WebView.ZoomFactor : 1;   // ページの拡大率で CSS ピクセルに直す
                at = new System.Windows.Point(p.X / zoom, p.Y / zoom);
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.PageMemo.MemoAddAtCursor", ex); }
        AddMemo(tab, core, true, at);
    }

    private void MemoClear_Click(object s, RoutedEventArgs e)
    {
        var tab = _current;
        var core = tab?.WebView.CoreWebView2;
        if (tab == null || core == null) return;
        ClearMemos(tab, core);
    }
}
