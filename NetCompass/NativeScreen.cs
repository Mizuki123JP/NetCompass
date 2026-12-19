using System.Runtime.InteropServices;
using System.Windows;

namespace NetCompass;

/// <summary>全画面表示のためのモニター範囲・マウス位置の取得（Win32）</summary>
internal static class NativeScreen
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);

    /// <summary>ウィンドウがあるモニター全体の範囲（タスクバーを含む。画面ピクセル単位）</summary>
    public static Rect? MonitorRect(IntPtr hwnd)
    {
        var mon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return null;
        return new Rect(mi.rcMonitor.Left, mi.rcMonitor.Top,
                        mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top);
    }

    /// <summary>ウィンドウがあるモニターの作業領域（タスクバーを除く。画面ピクセル単位）</summary>
    public static Rect? WorkRect(IntPtr hwnd)
    {
        var mon = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return null;
        return new Rect(mi.rcWork.Left, mi.rcWork.Top,
                        mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
    }

    /// <summary>マウスカーソルの画面上の位置（画面ピクセル単位）。WebView の上にあっても取得できる</summary>
    public static Point? CursorPos()
        => GetCursorPos(out var p) ? new Point(p.X, p.Y) : null;

    // ───────── MiniView 用：透明度・クリック透過・ホットキー・モニター判定 ─────────

    private const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x2;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong32(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong32(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern short GetKeyState(int vKey);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private static int GetExStyle(IntPtr hwnd)
        => IntPtr.Size == 8 ? (int)GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64() : GetWindowLong32(hwnd, GWL_EXSTYLE);

    private static void SetExStyle(IntPtr hwnd, int value)
    {
        if (IntPtr.Size == 8) SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(value));
        else SetWindowLong32(hwnd, GWL_EXSTYLE, value);
    }

    /// <summary>
    /// 不透明度（alpha: 255 が不透明）とクリック透過をまとめて反映する。
    /// transparent はマウスを素通りさせるか、layered は不透明度かクリック透過のどちらかが必要か。不要なときはレイヤード属性を外して、通常の描画（動画の再生など）に影響しないようにする。
    /// AllowsTransparency を使わないので、WebView2 は消えない
    /// </summary>
    public static int ApplyLayered(IntPtr hwnd, byte alpha, bool transparent, bool layered)
    {
        if (hwnd == IntPtr.Zero) return 0;
        int ex = GetExStyle(hwnd);
        if (!layered)
        {
            SetExStyle(hwnd, ex & ~(WS_EX_LAYERED | WS_EX_TRANSPARENT));
            return 0;
        }
        ex |= WS_EX_LAYERED;
        ex = transparent ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetExStyle(hwnd, ex);
        return SetLayeredWindowAttributes(hwnd, 0, alpha, LWA_ALPHA) ? 0 : Marshal.GetLastWin32Error();
    }

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hwnd, bool enable);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);

    private static string ClassOf(IntPtr h)
    {
        var sb = new System.Text.StringBuilder(128);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    private static List<IntPtr> Descendants(IntPtr parent)
    {
        var list = new List<IntPtr>();
        EnumChildWindows(parent, (h, _) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    /// <summary>
    /// ページ（WebView2）を載せている、こちらのプロセスの子ウィンドウ（WPF の HwndHost が作る入れ物）に、不透明度とクリック透過をかける。
    /// Chromium が作る別プロセスの子ウィンドウには、属性を一切触らない（触ると描画が壊れて、真っ黒・真っ白になる）。
    /// layered が false のときは属性を外す。戻り値は Win32 エラー（0 は成功）
    /// </summary>
    public static int SetPageLayer(IntPtr top, byte alpha, bool layered, bool transparent)
    {
        int err = 0;
        uint me = (uint)Environment.ProcessId;
        foreach (var h in Descendants(top))
        {
            if (GetParent(h) != top) continue;                 // 直接の子だけ
            GetWindowThreadProcessId(h, out var pid);
            if (pid != me || ClassOf(h).StartsWith("Chrome_", StringComparison.Ordinal)) continue;
            int ex = GetExStyle(h);
            if (!layered)
            {
                if ((ex & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) != 0) SetExStyle(h, ex & ~(WS_EX_LAYERED | WS_EX_TRANSPARENT));
                continue;
            }
            ex |= WS_EX_LAYERED;
            ex = transparent ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
            SetExStyle(h, ex);
            if (!SetLayeredWindowAttributes(h, 0, alpha, LWA_ALPHA)) err = Marshal.GetLastWin32Error();
        }
        return err;
    }

    /// <summary>
    /// ページのウィンドウがマウスを受け取らないようにする（無効にしておくと、クリックは背後のウィンドウへ抜ける）。
    /// 無効にしたものは store に覚えておき、blocked を false にしたときに元に戻す
    /// </summary>
    public static void SetPageInputBlocked(IntPtr top, bool blocked, List<IntPtr> store)
    {
        if (blocked)
        {
            foreach (var h in Descendants(top))
            {
                if (GetParent(h) == top) continue;             // こちらの入れ物は触らず、その中の Chromium のウィンドウだけ
                if (store.Contains(h) || !IsWindowEnabled(h)) continue;
                EnableWindow(h, false);
                store.Add(h);
            }
        }
        else
        {
            foreach (var h in store) { try { EnableWindow(h, true); } catch (Exception ignoredEx1) { Program.LogIgnored("NativeScreen.SetPageInputBlocked", ignoredEx1); } }
            store.Clear();
        }
    }

    // ───────── 最小化アニメーション用：元の位置の保存とモニター・タスクバーの範囲 ─────────

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public POINT ptMinPosition, ptMaxPosition;
        public RECT rcNormalPosition;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT wp);

    /// <summary>「通常のとき」の位置・大きさを、Windows が持っている形のまま取り出す（最小化から戻るときの場所）</summary>
    public static MovingRect? GetNormalPlacement(IntPtr hwnd)
    {
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref wp)) return null;
        var r = wp.rcNormalPosition;
        return new MovingRect { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
    }

    /// <summary>「通常のとき」の位置・大きさを書き換える（最小化したままで、戻る場所だけ直せる）</summary>
    public static void SetNormalPlacement(IntPtr hwnd, MovingRect r)
    {
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref wp)) return;
        wp.rcNormalPosition = new RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
        SetWindowPlacement(hwnd, ref wp);
    }

    /// <summary>ウィンドウの画面上の範囲（画面ピクセル単位）</summary>
    public static Rect? WindowRect(IntPtr hwnd)
        => GetWindowRect(hwnd, out var r) ? new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;

    /// <summary>指定の範囲（画面ピクセル単位）にいちばん近いモニターの作業領域（画面ピクセル単位）</summary>
    public static Rect? WorkRectFromRect(int left, int top, int right, int bottom)
    {
        var r = new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
        var mon = MonitorFromRect(ref r, 2 /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return null;
        return new Rect(mi.rcWork.Left, mi.rcWork.Top,
                        mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
    }

    /// <summary>マウスの左ボタンが押されているか</summary>
    public static bool LeftButtonDown() => (GetAsyncKeyState(0x01 /* VK_LBUTTON */) & 0x8000) != 0;

    /// <summary>Ctrl キーが押されているか</summary>
    public static bool CtrlDown() => (GetKeyState(0x11 /* VK_CONTROL */) & 0x8000) != 0;

    /// <summary>WM_MOVING で渡される RECT（画面ピクセル単位）の読み書き用</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MovingRect { public int Left, Top, Right, Bottom; }
}
