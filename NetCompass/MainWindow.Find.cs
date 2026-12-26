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
    // ───────── ページ内検索 ─────────

    private readonly DispatcherTimer _findTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private string _lastFindKey = "";

    private void Find_Click(object s, RoutedEventArgs e) => OpenFind();

    private void OpenFind() => AsyncHandler.Run(async () =>
    {
        // PDF も通常ページと同じ検索バーを使う（検索そのものは FindAsync がビューワー側の全ページ検索へ回す）
        FindBar.Visibility = Visibility.Visible;
        // ページからの返事を待つ前に検索欄へ移る（直後に打った文字が、ページ側に行かないように）
        var typed = FindBox.Text;
        FindBox.Focus();
        FindBox.SelectAll();
        // ページ上で文字を選んでいれば、それを検索語にする（待っている間に入力していたら、入力を優先する）
        var core = _current?.WebView.CoreWebView2;
        if (core != null)
        {
            try
            {
                var r = await core.ExecuteScriptAsync("window.getSelection().toString()");
                var sel = (JsonSerializer.Deserialize<string>(r) ?? "").Trim();
                if (sel.Length > 0 && sel.Length <= 200 && !sel.Contains('\n')
                    && FindBar.Visibility == Visibility.Visible && FindBox.Text == typed)
                {
                    FindBox.Text = sel;
                    FindBox.SelectAll();
                }
            }
            catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.Find.OpenFind", ignoredEx1); }
        }
    }, "MainWindow.OpenFind");

    private void CloseFind()
    {
        FindBar.Visibility = Visibility.Collapsed;
        _findTimer.Stop();
        _lastFindKey = "";
        FindCount.Text = "";
        _ = ClearFindAsync(_current);
        _current?.WebView.Focus();
    }

    private static async Task ClearFindAsync(BrowserTab? tab)
    {
        var core = tab?.WebView.CoreWebView2;
        if (core == null) return;
        try { await core.ExecuteScriptAsync("window.__ncFind && window.__ncFind.clear(); window.ncPdfFindClear && window.ncPdfFindClear()"); } catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.Find.ClearFindAsync", ignoredEx2); }
    }

    private static string JsBool(System.Windows.Controls.Primitives.ToggleButton b) => b.IsChecked == true ? "true" : "false";

    private async Task<(int Count, int Index, bool Error)?> RunFindAsync(CoreWebView2 core, string call)
    {
        try
        {
            var raw = await core.ExecuteScriptAsync(FindScript.Js + call);
            var inner = JsonSerializer.Deserialize<string>(raw);
            if (inner == null) return null;
            using var doc = JsonDocument.Parse(inner);
            var r = doc.RootElement;
            return (r.GetProperty("count").GetInt32(), r.GetProperty("index").GetInt32(),
                    r.TryGetProperty("error", out var er) && er.GetBoolean());
        }
        catch (Exception ignoredEx3) { Program.LogIgnored("MainWindow.Find.JsBool", ignoredEx3); return null; }
    }

    /// <summary>dir=0 で新しく検索、+1 / -1 で次・前の一致へ移動</summary>
    private async Task FindAsync(int dir)
    {
        var core = _current?.WebView.CoreWebView2;
        if (core == null) return;
        var q = FindBox.Text;
        if (q.Length == 0)
        {
            _lastFindKey = "";
            FindCount.Text = "";
            await ClearFindAsync(_current);
            return;
        }

        if (PdfViewerHost.IsViewing(core)) { await FindPdfAsync(core, q, dir); return; }

        string key = $"{q}|{JsBool(FindCase)}|{JsBool(FindWord)}|{JsBool(FindRegex)}|{core.PageUrl()}";
        string search = $"window.__ncFind.search({JsonSerializer.Serialize(q)},{JsBool(FindCase)},{JsBool(FindWord)},{JsBool(FindRegex)})";
        bool fresh = dir == 0 || key != _lastFindKey;
        _lastFindKey = key;

        var res = await RunFindAsync(core, fresh ? search : $"window.__ncFind.go({dir})");
        if (res != null && !fresh && res.Value.Count == 0) res = await RunFindAsync(core, search);   // 強調が消えていたとき
        if (res == null) { FindCount.Text = ""; return; }

        var (count, index, error) = res.Value;
        ShowFindResult(count, index, error);
    }

    private void ShowFindResult(int count, int index, bool error)
    {
        if (count == 0) FindCount.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB0, 0x30, 0x30));
        else FindCount.SetResourceReference(TextBlock.ForegroundProperty, "C_4B5A75");   // テーマに追従
        FindCount.Text = error ? "正規表現が正しくありません"
                       : count == 0 ? "見つかりません"
                       : $"{index + 1} / {count}{(count >= 5000 ? "+" : "")}";
    }

    private int _pdfFindSeq;

    /// <summary>PDF ビューワーは表示中のページしか DOM に無いので、ビューワー側の全ページ検索に任せる。
    /// ExecuteScriptAsync は Promise を待てないので、検索を始めさせたあと、終わるまで状態を見に行く</summary>
    private async Task FindPdfAsync(CoreWebView2 core, string q, int dir)
    {
        int seq = ++_pdfFindSeq;
        _lastFindKey = "";
        try
        {
            await core.ExecuteScriptAsync($"window.ncPdfFind({JsonSerializer.Serialize(q)},{JsBool(FindCase)},{JsBool(FindWord)},{JsBool(FindRegex)},{dir})");
            for (int i = 0; i < 1200 && seq == _pdfFindSeq; i++)   // 100ms 間隔で最大 2 分
            {
                var raw = await core.ExecuteScriptAsync("window.ncPdfFindState ? window.ncPdfFindState() : null");
                var inner = JsonSerializer.Deserialize<string>(raw);
                if (inner == null || seq != _pdfFindSeq) return;
                using var doc = JsonDocument.Parse(inner);
                var r = doc.RootElement;
                bool busy = r.GetProperty("busy").GetBoolean();
                if (busy) FindCount.Text = "検索中...";
                else { ShowFindResult(r.GetProperty("count").GetInt32(), r.GetProperty("index").GetInt32(), r.GetProperty("error").GetBoolean()); return; }
                await Task.Delay(100);
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Find.FindPdfAsync", ex); }
    }

    private void FindBox_TextChanged(object s, TextChangedEventArgs e) { _findTimer.Stop(); _findTimer.Start(); }
    private void FindBox_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _findTimer.Stop();
            _ = FindAsync(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            e.Handled = true;
        }
    }
    private void FindPrev_Click(object s, RoutedEventArgs e) => _ = FindAsync(-1);
    private void FindNext_Click(object s, RoutedEventArgs e) => _ = FindAsync(1);
    private void FindOpt_Click(object s, RoutedEventArgs e) => _ = FindAsync(0);
    private void FindClose_Click(object s, RoutedEventArgs e) => CloseFind();
}
