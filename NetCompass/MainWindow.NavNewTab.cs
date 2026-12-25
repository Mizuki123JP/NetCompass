using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 戻る・進む・再読み込みを、中クリックか Ctrl+クリックで新しいタブに開く ─────────

    private Button? _middleNavButton;

    private void SetupNavNewTab()
    {
        foreach (var button in new[] { BackBtn, ForwardBtn, RefreshBtn })
        {
            button.PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                _middleNavButton = button;
                e.Handled = true;
            };
            button.PreviewMouseUp += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                // 押したボタンの上で離したときだけ
                bool clicked = _middleNavButton == button && button.IsMouseOver;
                _middleNavButton = null;
                e.Handled = true;
                if (clicked) OpenNavInNewTab(button);
            };
        }
    }

    /// <summary>ボタンを Ctrl を押しながらクリックしたときは、新しいタブに開いて true（メニューやキー操作は対象外）</summary>
    private bool TryCtrlClickNav(object sender)
    {
        if (sender is not Button button || Keyboard.Modifiers != ModifierKeys.Control) return false;
        OpenNavInNewTab(button);
        return true;
    }

    /// <summary>戻る先・進む先・いまのページを、裏のタブで開く。元のタブは動かさない</summary>
    private void OpenNavInNewTab(Button button) => AsyncHandler.Run(async () =>
    {
        var tab = _current;
        if (tab == null) return;
        string? url = button == RefreshBtn ? TabUrl(tab) : await HistoryNeighborUrlAsync(tab, button == BackBtn ? -1 : 1);
        // ポータルは新しいタブでも開ける。そのほかの、アドレスの無いページは開けない
        if (url == null || !(url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                             || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("netcompass://", StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = "このページは、新しいタブで開けません";
            return;
        }
        await AddTabAsync(url, group: tab.IsPinned ? null : tab.Group, parent: tab, background: true);
    }, "MainWindow.OpenNavInNewTab");

    private static async Task<string?> HistoryNeighborUrlAsync(BrowserTab tab, int step)
    {
        var core = tab.WebView.CoreWebView2;
        if (core == null) return null;
        var json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
        using var doc = JsonDocument.Parse(json);
        int index = doc.RootElement.GetProperty("currentIndex").GetInt32() + step;
        var entries = doc.RootElement.GetProperty("entries");
        if (index < 0 || index >= entries.GetArrayLength()) return null;
        var url = entries[index].GetProperty("url").GetString();
        return url == null ? null : PdfViewerHost.ToPageUrl(url);
    }
}
