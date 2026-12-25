using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── タブをウィンドウの外へドラッグして、別のウィンドウへ移すか、新しいウィンドウにする ─────────

    /// <summary>離した位置（画面の実ピクセル）</summary>
    private readonly record struct TabDropPoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct TearPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TearRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", EntryPoint = "GetCursorPos")]
    private static extern bool TearCursorPos(out TearPoint p);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool TearWindowRect(IntPtr hwnd, out TearRect r);

    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
    private static extern IntPtr TearWindowAt(TearPoint p);

    [DllImport("user32.dll", EntryPoint = "GetAncestor")]
    private static extern IntPtr TearRootWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    private static extern bool TearSetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>ポインタの下にある、ほかの NetCompass のウィンドウ（無ければ null）</summary>
    private MainWindow? OtherWindowAt(TearPoint p)
    {
        var under = TearRootWindow(TearWindowAt(p), 2 /* GA_ROOT */);
        return Application.Current.Windows.OfType<MainWindow>()
            .FirstOrDefault(w => w != this && w.IsVisible && !w.IsHiddenHost && new WindowInteropHelper(w).Handle == under);
    }

    private bool IsInThisWindow(TearPoint p)
        => TearWindowRect(new WindowInteropHelper(this).Handle, out var r)
           && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    /// <summary>移せるときは「＋」の付いた矢印、Stealth と通常のウィンドウの間では禁止の印にする</summary>
    private void TabDrag_Feedback(BrowserTab tab, GiveFeedbackEventArgs e)
    {
        if (!_tabs.Contains(tab) || !TearCursorPos(out var p)) return;
        ClearDropPreviewsAwayFrom(p, tab);
        var other = OtherWindowAt(p);
        if (other == null && (IsInThisWindow(p) || MoveTabBlockReason(tab) != null)) return;
        if (other != null && MoveTabBlockReason(tab, toWindow: true) != null) return;
        var cursor = other != null && other.IsStealth != IsStealth
            ? TearLoadCursor(IntPtr.Zero, 32648 /* IDC_NO */)
            : NewWindowCursor(VisualTreeHelper.GetDpi(this).DpiScaleX);
        if (cursor == IntPtr.Zero) return;
        // ポインタがアプリの外にあると Mouse.SetCursor は効かないので、Windows の機能で直接切り替える
        TearSetCursor(cursor);
        e.UseDefaultCursors = false;
        e.Handled = true;
    }

    [DllImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static extern IntPtr TearLoadCursor(IntPtr instance, int id);

    /// <summary>ウィンドウの外か、ほかのウィンドウの上でタブを離したとき</summary>
    private void DropTabOutside(BrowserTab tab, BrowserTab? before, TearPoint? at = null)
    {
        TearPoint p;
        if (at is { } given) p = given;
        else if (!TearCursorPos(out p)) return;
        if (!_tabs.Contains(tab)) return;
        var other = OtherWindowAt(p);
        if (other == null && IsInThisWindow(p)) return;
        if (other != null && other.IsStealth != IsStealth) { StatusText.Text = "Stealth と通常のウィンドウの間では、タブを移動できません"; return; }
        if (MoveTabBlockReason(tab, toWindow: other != null) is { } reason) { StatusText.Text = reason; return; }
        // タブを押した時点で選ばれているので、押す前に見ていたタブ（分割表示ならその組）に戻してから移す
        if (before != null && before != tab && _tabs.Contains(before)) Select(before);
        if (other != null) MoveTabToWindow(tab, other, p);
        else MoveTabToNewWindow(tab, new TabDropPoint(p.X, p.Y));
    }

    /// <summary>タブを、読み込み直さずに別のウィンドウへ移す。タブの上で離したときはその位置へ、ほかは末尾へ。
    /// 最後の1つを移したときは、元のウィンドウを閉じる</summary>
    private void MoveTabToWindow(BrowserTab tab, MainWindow target, TearPoint p)
    {
        var slot = target.FindDropSlot(target.TabBarGrid.PointFromScreen(new Point(p.X, p.Y)));   // タブが増える前の並びで、離した位置を調べる
        target.ClearDropPreview();
        try
        {
            DetachTab(tab, refill: false);
            tab.Group = null;   // グループは、ウィンドウごとのもの
            tab.IsMultiSelected = false;
            RefreshGroups();
            target.AdoptTab(tab);
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.MoveTabToWindow", ex);
            if (!target.OwnsTab(tab))
            {
                // 受け取れなかった：タブを失わないように、元のウィンドウへ戻す
                target.RollbackAdopt(tab);
                if (!_tabs.Contains(tab)) AdoptTab(tab);
                StatusText.Text = "タブを移動できませんでした";
                return;
            }
        }
        if (slot is { } at && at.Target.IsPinned == tab.IsPinned) target.MoveTabBeside(tab, at.Target, at.After);
        if (_tabs.Count == 0) Close();
        target.SaveSession();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TearIconInfo { public bool IsIcon; public int HotX, HotY; public IntPtr Mask, Color; }

    [DllImport("user32.dll", EntryPoint = "SetCursor")]
    private static extern IntPtr TearSetCursor(IntPtr cursor);

    [DllImport("user32.dll", EntryPoint = "GetIconInfo")]
    private static extern bool TearGetIconInfo(IntPtr icon, out TearIconInfo info);

    [DllImport("user32.dll", EntryPoint = "CreateIconIndirect")]
    private static extern IntPtr TearCreateIcon(ref TearIconInfo info);

    [DllImport("user32.dll", EntryPoint = "DestroyIcon")]
    private static extern bool TearDestroyIcon(IntPtr icon);

    [DllImport("gdi32.dll", EntryPoint = "DeleteObject")]
    private static extern bool TearDeleteObject(IntPtr obj);

    private static IntPtr _newWindowCursor;
    private static double _newWindowCursorScale;

    /// <summary>矢印と「＋」のカーソルを描いて作る。一度作ったら使い回し、拡大率が変わったときだけ作り直す</summary>
    private static IntPtr NewWindowCursor(double scale)
    {
        if (_newWindowCursor != IntPtr.Zero && _newWindowCursorScale == scale) return _newWindowCursor;
        try
        {
            int size = (int)Math.Round(32 * scale);
            using var bmp = new System.Drawing.Bitmap(size, size);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.ScaleTransform((float)scale, (float)scale);
                // 矢印（先端が左上の角）
                System.Drawing.Point[] arrow = { new(0, 0), new(0, 17), new(4, 13), new(7, 20), new(10, 19), new(7, 12), new(12, 12) };
                g.FillPolygon(System.Drawing.Brushes.White, arrow);
                g.DrawPolygon(System.Drawing.Pens.Black, arrow);
                // 右下の「＋」
                g.FillRectangle(System.Drawing.Brushes.White, 14, 17, 12, 12);
                g.DrawRectangle(System.Drawing.Pens.Black, 14, 17, 12, 12);
                g.FillRectangle(System.Drawing.Brushes.Black, 17, 22, 7, 3);
                g.FillRectangle(System.Drawing.Brushes.Black, 19, 20, 3, 7);
            }
            var icon = bmp.GetHicon();
            try
            {
                if (!TearGetIconInfo(icon, out var info)) return IntPtr.Zero;
                info.IsIcon = false;   // カーソルにして、指す位置を矢印の先端にする
                info.HotX = info.HotY = 0;
                var made = TearCreateIcon(ref info);
                TearDeleteObject(info.Mask);
                TearDeleteObject(info.Color);
                if (made == IntPtr.Zero) return IntPtr.Zero;
                if (_newWindowCursor != IntPtr.Zero) TearDestroyIcon(_newWindowCursor);
                _newWindowCursorScale = scale;
                return _newWindowCursor = made;
            }
            finally { TearDestroyIcon(icon); }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.TearOff.NewWindowCursor", ex); return IntPtr.Zero; }
    }

    /// <summary>タブ欄のあたりがポインタの下に来るように置く。画面の外へはみ出して、つかめなくならないようにする</summary>
    private void MoveToDropPoint(TabDropPoint at)
    {
        var scale = VisualTreeHelper.GetDpi(this);
        var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(at.X, at.Y)).WorkingArea;
        int x = at.X - (int)(120 * scale.DpiScaleX);
        int y = at.Y - (int)(16 * scale.DpiScaleY);
        x = Math.Max(area.Left, Math.Min(x, area.Right - (int)(240 * scale.DpiScaleX)));
        y = Math.Max(area.Top, Math.Min(y, area.Bottom - (int)(120 * scale.DpiScaleY)));
        TearSetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 /* NOSIZE | NOZORDER */);
    }
}
