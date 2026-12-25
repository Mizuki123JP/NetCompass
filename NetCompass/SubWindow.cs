using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace NetCompass;

/// <summary>サブウィンドウの共通処理：メインを止めずに開く・最小化させない</summary>
internal static class SubWindow
{
    /// <summary>モードレスで開く。同じ種類の画面がすでにあれば、それを前に出す</summary>
    public static void Open(Window win, Action? closed = null)
    {
        foreach (Window w in Application.Current.Windows)
        {
            if (ReferenceEquals(w, win) || !w.IsVisible || w.GetType() != win.GetType() || w.Title != win.Title) continue;
            win.Close();
            w.Activate();
            return;
        }
        // モードレスでは IsCancel のボタン（Esc を含む）が画面を閉じないので、ここで閉じる
        win.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is Button { IsCancel: true }) win.Close();
        }), true);
        if (closed != null) win.Closed += (_, _) => closed();
        win.Show();
    }

    /// <summary>OK で閉じる（モーダルでもモードレスでも使える）</summary>
    public static void Accept(Window win)
    {
        try { win.DialogResult = true; }
        catch (InvalidOperationException) { win.Close(); }
    }

    /// <summary>
    /// 持ち主のある画面は最小化させない。タスクバーに出ないため、最小化すると
    /// 画面の左下に小さな枠だけが残り、操作できなくなることがある。
    /// </summary>
    public static void BlockMinimize(Window w)
    {
        if (w.Owner == null) return;
        // メイン画面から開いたモードレスの画面は、後でメインの後ろに回れるようにする
        if (w.Owner is MainWindow main && !ComponentDispatcher.IsThreadModal
            && w is not (MainWindow or PopupWindow or WebAppWindow or MiniViewWindow or UpdateWizardWindow or TranslateWindow))
            w.Dispatcher.BeginInvoke(() => Detach(w, main));   // 中央に表示されたあとで切り離す
        if (w.ResizeMode == ResizeMode.CanMinimize) w.ResizeMode = ResizeMode.NoResize;
        if (w.Template?.FindName("MinBtn", w) is UIElement min) min.Visibility = Visibility.Collapsed;
        // ウィンドウの形式は書き換えず（標準のボタンが独自タイトルバーに重なるため）、最小化の命令だけを無視する
        if (PresentationSource.FromVisual(w) is HwndSource source)
        {
            source.RemoveHook(IgnoreMinimize);
            source.AddHook(IgnoreMinimize);
        }
        w.StateChanged -= Restore;
        w.StateChanged += Restore;   // 念のため、最小化されてもすぐ戻す
    }

    private static readonly ConditionalWeakTable<Window, Window> Origins = new();

    /// <summary>持ち主（切り離した画面は、開いたもとのメイン画面）</summary>
    public static Window? OwnerOf(Window w) => w.Owner ?? (Origins.TryGetValue(w, out var o) ? o : null);

    // Owner があると常にメインより手前になるので外し、タスクバーから呼び戻せるようにする
    private static void Detach(Window w, Window main)
    {
        if (!w.IsVisible || !ReferenceEquals(w.Owner, main)) return;
        Origins.AddOrUpdate(w, main);
        w.Owner = null;
        w.ShowInTaskbar = true;
        // 切り替えたあとに、枠を作り直させる（独自タイトルバーの描き直し）
        SetWindowPos(new WindowInteropHelper(w).Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0037);   // 位置・大きさ・順番は変えない + FRAMECHANGED
        // メイン画面を閉じたら、一緒に閉じる
        EventHandler close = (_, _) => w.Close();
        main.Closed += close;
        w.Closed += (_, _) => main.Closed -= close;
    }

    private static void Restore(object? s, EventArgs e)
    {
        if (s is Window { WindowState: WindowState.Minimized } w) w.WindowState = WindowState.Normal;
    }

    private static IntPtr IgnoreMinimize(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0112 && (wParam.ToInt64() & 0xFFF0) == 0xF020) handled = true;   // WM_SYSCOMMAND / SC_MINIMIZE
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
