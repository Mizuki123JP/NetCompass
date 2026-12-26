using System.Windows.Input;
using System.Windows.Interop;

namespace NetCompass;

/// <summary>
/// 中ボタンを押しながらホイールを回して、タブを移動する。
/// ページ（WebView2）の上のホイールは WPF に届かないので、低レベルフック（InputHook.cs）で受け取る
/// </summary>
public partial class MainWindow
{
    private bool _middleWheelUsed;       // この中ボタンの押下でタブを移動した（離しても、タブを閉じたりしない）
    private BrowserTab? _middleCloseTab;

    private void InitInputHook()
    {
        IntPtr hwnd = IntPtr.Zero;
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            InputHook.Register(hwnd, Dispatcher, OnAltTap, OnMiddleWheel, () => _middleWheelUsed = false);
        };
        Closed += (_, _) => InputHook.Unregister(hwnd);
        Deactivated += (_, _) => _middleCloseTab = null;
    }

    private void OnMiddleWheel(int steps)
    {
        if (_windowClosed) return;
        if (!_middleWheelUsed) SuppressMiddleClickInPage();
        _middleWheelUsed = true;
        for (int i = 0; i < Math.Abs(steps); i++) SwitchTab(steps > 0 ? -1 : 1);   // 上へ回すと左、下へ回すと右
    }

    /// <summary>移動前のページで、リンクの中クリック（新しいタブで開く）が起きないようにする。次にボタンを押した時点で解除する</summary>
    private void SuppressMiddleClickInPage()
    {
        const string js = "(()=>{const stop=e=>{if(e.button===1){e.preventDefault();e.stopImmediatePropagation();}};"
            + "const end=()=>{removeEventListener('auxclick',stop,true);removeEventListener('mousedown',end,true);};"
            + "addEventListener('auxclick',stop,true);addEventListener('mousedown',end,true);})()";
        if (_current is not { } tab || tab.WebView.CoreWebView2 is not { } core) return;
        try
        {
            _ = core.ExecuteScriptAsync(js);
            foreach (var f in tab.Frames.Where(f => f.Core == core).ToList()) _ = f.Frame.ExecuteScriptAsync(js);
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.SuppressMiddleClick", ex); }
    }

    /// <summary>タブの中クリックで閉じる操作は、移動に使わなかったときだけ、ボタンを離した時点で行う</summary>
    private void MiddleWheel_MouseUp(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        var tab = _middleCloseTab;
        _middleCloseTab = null;
        if (_middleWheelUsed) { e.Handled = true; return; }
        if (tab != null && _tabs.Contains(tab) && (e.OriginalSource as System.Windows.FrameworkElement)?.DataContext == tab)
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }
}
