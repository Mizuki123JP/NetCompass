using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>
/// Alt の単体押しと、中ボタン＋ホイールを受け取る低レベルフック（v1.10.9）。
/// 画面のスレッドに置くと、処理が詰まったときに Windows がフックを黙って外すので、専用のスレッドで動かす。
/// 画面の操作は、すべて各ウィンドウの Dispatcher に渡す
/// </summary>
internal static class InputHook
{
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseData { public Point Pt; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public Point Pt; }

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")] private static extern IntPtr SetHook(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private sealed record Target(Dispatcher Dispatcher, Action AltTap, Action<int> Wheel, Action MiddleDown);
    private static readonly ConcurrentDictionary<IntPtr, Target> Targets = new();
    private static readonly HookProc KeyProc = OnKey, MouseProc = OnMouse;   // 回収されないように持っておく
    private static Thread? _thread;
    private static IntPtr _altWindow;   // Alt を単体で押している間の、そのウィンドウ（ほかのキーやマウスを使ったら 0）
    private static int _wheelRest;

    public static void Register(IntPtr hwnd, Dispatcher dispatcher, Action altTap, Action<int> wheel, Action middleDown)
    {
        Targets[hwnd] = new Target(dispatcher, altTap, wheel, middleDown);
        if (_thread != null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "NetCompass.InputHook", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public static void Unregister(IntPtr hwnd) => Targets.TryRemove(hwnd, out _);

    private static void Run()
    {
        var module = GetModuleHandle(null);
        if (SetHook(13 /* WH_KEYBOARD_LL */, KeyProc, module, 0) == IntPtr.Zero
            | SetHook(14 /* WH_MOUSE_LL */, MouseProc, module, 0) == IntPtr.Zero)
            Program.LogIgnored("InputHook.Run", new System.ComponentModel.Win32Exception());
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
    }

    private static IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(lParam);
                int msg = (int)wParam;
                bool down = msg is 0x100 or 0x104;
                if (vk is 0x12 or 0xA4 or 0xA5)
                {
                    if (down)
                    {
                        if (GetAsyncKeyState(vk) >= 0)   // キーリピートは数えない（フックの時点では、今回の入力はまだ状態に反映されていない）
                        {
                            bool other = new[] { 0x01, 0x02, 0x04, 0x10, 0x11, 0x5B, 0x5C }.Any(k => GetAsyncKeyState(k) < 0);
                            var front = GetForegroundWindow();
                            _altWindow = !other && Targets.ContainsKey(front) ? front : IntPtr.Zero;
                        }
                    }
                    else
                    {
                        if (_altWindow != IntPtr.Zero && _altWindow == GetForegroundWindow() && Targets.TryGetValue(_altWindow, out var t))
                            t.Dispatcher.BeginInvoke(t.AltTap, DispatcherPriority.Input);
                        _altWindow = IntPtr.Zero;
                    }
                }
                // 0x07・0xE8・0xFF は入力補助ソフトが送る空のキー、0xF0～0xF6 は日本語キーボードの切り替えキー
                else if (down && vk is not (0x07 or 0xE8 or 0xFF or (>= 0xF0 and <= 0xF6))) _altWindow = IntPtr.Zero;
            }
        }
        catch (Exception ex) { Program.LogIgnored("InputHook.OnKey", ex); }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            int msg = (int)wParam;
            if (code >= 0 && msg is 0x201 or 0x204 or 0x207 or 0x20A or 0x20B or 0x20E)
            {
                _altWindow = IntPtr.Zero;
                var front = GetForegroundWindow();
                if (msg == 0x207)
                {
                    _wheelRest = 0;
                    if (Targets.TryGetValue(front, out var t)) t.Dispatcher.BeginInvoke(t.MiddleDown, DispatcherPriority.Input);
                }
                else if (msg == 0x20A && GetAsyncKeyState(0x04) < 0 && App.Settings.Data.MiddleWheelTabSwitch
                         && Targets.TryGetValue(front, out var target))
                {
                    var m = Marshal.PtrToStructure<MouseData>(lParam);
                    if (GetAncestor(WindowFromPoint(m.Pt), 2 /* GA_ROOT */) == front)
                    {
                        _wheelRest += (short)(m.Data >> 16);
                        int steps = _wheelRest / 120;   // 細かく送るホイールは、1目盛り分たまってから
                        _wheelRest %= 120;
                        target.Dispatcher.BeginInvoke(target.Wheel, DispatcherPriority.Input, steps);
                        return 1;   // ページのスクロールには使わせない
                    }
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("InputHook.OnMouse", ex); }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }
}
