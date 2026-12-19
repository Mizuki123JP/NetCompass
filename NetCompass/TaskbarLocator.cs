using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace NetCompass;

/// <summary>タスクバーにある、自分のウィンドウのボタンの場所を探す（最小化アニメーションの行き先）</summary>
internal static class TaskbarLocator
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);

    /// <summary>モニター（画面ピクセル単位）にあるタスクバーのうち、タイトルが一致するボタン、なければ「NetCompass」を含むボタンの範囲（画面ピクセル単位）。
    /// UI Automation を使うので時間がかかることがある（別スレッドで呼ぶ）。見つからなければ null</summary>
    public static Rect? FindButton(string windowTitle, Rect monitorPx)
    {
        try
        {
            var trays = new List<IntPtr>();
            var main = FindWindow("Shell_TrayWnd", null);
            if (main != IntPtr.Zero) trays.Add(main);
            for (var h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_SecondaryTrayWnd", null); h != IntPtr.Zero;
                 h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null))
                trays.Add(h);

            Rect? best = null; int bestScore = 0;
            foreach (var tray in trays)
            {
                var root = AutomationElement.FromHandle(tray);
                var buttons = root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                foreach (AutomationElement b in buttons)
                {
                    var name = b.Current.Name ?? "";
                    var r = b.Current.BoundingRectangle;
                    if (r.IsEmpty || r.Width < 4 || r.Height < 4 || double.IsInfinity(r.Width)) continue;
                    var c = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
                    if (!monitorPx.Contains(c)) continue;   // 別のモニターのタスクバーは対象外
                    int score = windowTitle.Length > 0 && name.Contains(windowTitle, StringComparison.OrdinalIgnoreCase) ? 2
                              : name.Contains("NetCompass", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                    if (score > bestScore) { bestScore = score; best = r; }
                }
            }
            return best;
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("TaskbarLocator.FindButton", ignoredEx1); return null; }
    }

    /// <summary>ボタンが見つからないときの目安：タスクバーがある辺の、モニターの中央あたり（画面ピクセル単位）</summary>
    public static Point Fallback(Rect monitorPx, Rect workPx)
    {
        double midX = monitorPx.Left + monitorPx.Width / 2, midY = monitorPx.Top + monitorPx.Height / 2;
        if (workPx.Top > monitorPx.Top + 1) return new Point(midX, monitorPx.Top + (workPx.Top - monitorPx.Top) / 2);          // 上
        if (workPx.Left > monitorPx.Left + 1) return new Point(monitorPx.Left + (workPx.Left - monitorPx.Left) / 2, midY);    // 左
        if (workPx.Right < monitorPx.Right - 1) return new Point(workPx.Right + (monitorPx.Right - workPx.Right) / 2, midY);  // 右
        return new Point(midX, workPx.Bottom + Math.Max(0, (monitorPx.Bottom - workPx.Bottom) / 2));                          // 下（自動で隠れる場合も含む）
    }
}
