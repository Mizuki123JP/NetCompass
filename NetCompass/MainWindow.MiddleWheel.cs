using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace NetCompass;

/// <summary>
/// 中ボタンを押しながらホイールを回して、タブを移動する。
/// ページ（WebView2）の上のホイールは WPF に届かないので、このウィンドウが手前にある間だけマウスフックで受け取る
/// </summary>
public partial class MainWindow
{
    private delegate IntPtr MouseHookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookData { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct HookPoint { public int X, Y; }

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")] private static extern IntPtr SetMouseHook(int id, MouseHookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll", EntryPoint = "UnhookWindowsHookEx")] private static extern bool RemoveMouseHook(IntPtr hook);
    [DllImport("user32.dll", EntryPoint = "CallNextHookEx")] private static extern IntPtr NextMouseHook(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] private static extern IntPtr HookModule(string? name);
    [DllImport("user32.dll", EntryPoint = "GetAsyncKeyState")] private static extern short HookKeyState(int key);
    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")] private static extern IntPtr HookWindowAt(HookPoint p);
    [DllImport("user32.dll", EntryPoint = "GetAncestor")] private static extern IntPtr HookRootWindow(IntPtr hwnd, uint flags);

    private IntPtr _mouseHook;
    private MouseHookProc? _mouseProc;   // フックの間、回収されないように持っておく
    private bool _middleWheelUsed;       // この中ボタンの押下でタブを移動した（離しても、タブを閉じたりしない）
    private int _wheelRest;
    private BrowserTab? _middleCloseTab;

    private void StartMiddleWheel()
    {
        if (_mouseHook != IntPtr.Zero) return;
        _mouseProc = OnMouseHook;
        _mouseHook = SetMouseHook(14 /* WH_MOUSE_LL */, _mouseProc, HookModule(null), 0);
    }

    private void StopMiddleWheel()
    {
        if (_mouseHook != IntPtr.Zero) RemoveMouseHook(_mouseHook);
        _mouseHook = IntPtr.Zero;
        _middleCloseTab = null;
    }

    private IntPtr OnMouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                int msg = (int)wParam;
                if (msg == 0x207) { _middleWheelUsed = false; _wheelRest = 0; }   // 中ボタンを押した
                else if (msg == 0x20A && App.Settings.Data.MiddleWheelTabSwitch && HookKeyState(0x04) < 0)   // ホイール＋中ボタン
                {
                    var m = Marshal.PtrToStructure<MouseHookData>(lParam);
                    var under = HookWindowAt(new HookPoint { X = m.X, Y = m.Y });
                    if (HookRootWindow(under, 2 /* GA_ROOT */) == new WindowInteropHelper(this).Handle)
                    {
                        _middleWheelUsed = true;
                        _wheelRest += (short)(m.Data >> 16);
                        int steps = _wheelRest / 120;   // 細かく送るホイールは、1目盛り分たまってから
                        _wheelRest %= 120;
                        if (steps != 0)
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                for (int i = 0; i < Math.Abs(steps); i++) SwitchTab(steps > 0 ? -1 : 1);   // 上へ回すと左、下へ回すと右
                            }));
                        return 1;   // ページのスクロールには使わせない
                    }
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.MiddleWheel", ex); }
        return NextMouseHook(_mouseHook, code, wParam, lParam);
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
