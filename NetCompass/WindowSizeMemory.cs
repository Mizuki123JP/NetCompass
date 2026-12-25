using System.Windows;

namespace NetCompass;

/// <summary>一覧などのウィンドウの大きさを覚えて、次に開くときも同じ大きさにする</summary>
public static class WindowSizeMemory
{
    /// <summary>コンストラクターの InitializeComponent() のすぐ後で呼ぶ（表示前に大きさを決めると、中央寄せもずれない）</summary>
    public static void Attach(Window window, string? name = null)
    {
        var key = name ?? window.GetType().Name;   // コードで作る画面は、型が Window になるので名前を渡す
        if (App.Settings.Data.WindowSizes.TryGetValue(key, out var size) && size is { Length: 2 })
        {
            var work = SystemParameters.WorkArea;   // 画面が小さくなっていても、はみ出さない
            window.Width = Math.Max(window.MinWidth, Math.Min(size[0], work.Width));
            window.Height = Math.Max(window.MinHeight, Math.Min(size[1], work.Height));
        }
        window.Closing += (_, _) =>
        {
            // 最大化・最小化していたときは、元の大きさのほうを覚える
            var r = window.WindowState == WindowState.Normal
                ? new Rect(0, 0, window.ActualWidth, window.ActualHeight) : window.RestoreBounds;
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return;
            App.Settings.Data.WindowSizes[key] = new[] { Math.Round(r.Width), Math.Round(r.Height) };
            App.Settings.Save();
        };
    }
}
