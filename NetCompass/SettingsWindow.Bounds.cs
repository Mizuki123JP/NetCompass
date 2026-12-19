using System.Windows;
using System.Windows.Media;

namespace NetCompass;

// 環境設定のウィンドウの位置と大きさを覚えて、次に開くときに戻す
public partial class SettingsWindow
{
    // これより狭いと、右側の項目が見切れる
    private const double SafeMinWidth = 720, SafeMinHeight = 420;

    private void RestoreBoundsFromSettings()
    {
        var wa = SystemParameters.WorkArea;
        // 小さい画面や拡大表示では、最小の大きさも画面に合わせる
        MinWidth = Math.Min(SafeMinWidth, wa.Width - 20);
        MinHeight = Math.Min(SafeMinHeight, wa.Height - 20);
        // 保存が無い・使えないときの大きさ（位置は、XAML の CenterOwner）
        Width = Math.Min(780, wa.Width - 20);
        Height = Math.Min(Math.Clamp(wa.Height * 0.82, SafeMinHeight, 720), wa.Height - 20);

        if (App.Settings.Data.SettingsWindowBounds is not { Length: 5 } b || !b.All(double.IsFinite)) return;
        double left = b[0], top = b[1], w = b[2], h = b[3];
        if (w < MinWidth || h < MinHeight) return;   // 極端に小さい値は使わない

        // 保存した位置にいちばん近いモニターの作業領域（画面ピクセル）を、WPF の単位に直して調べる
        var dpi = VisualTreeHelper.GetDpi(this);
        var px = NativeScreen.WorkRectFromRect(
            (int)(left * dpi.DpiScaleX), (int)(top * dpi.DpiScaleY),
            (int)((left + w) * dpi.DpiScaleX), (int)((top + h) * dpi.DpiScaleY));
        var area = px is { } r
            ? new Rect(r.X / dpi.DpiScaleX, r.Y / dpi.DpiScaleY, r.Width / dpi.DpiScaleX, r.Height / dpi.DpiScaleY)
            : wa;

        // タイトルバーがまったく操作できない位置なら、初期の大きさ・位置で開く
        var bar = Rect.Intersect(area, new Rect(left, top, w, 30));
        if (bar.IsEmpty || bar.Width < 100 || bar.Height < 15) return;

        // 少しはみ出すだけなら、全体が画面に入るように寄せる
        Width = Math.Max(MinWidth, Math.Min(w, area.Width));
        Height = Math.Max(MinHeight, Math.Min(h, area.Height));
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Math.Max(area.Left, Math.Min(left, area.Right - Width));
        Top = Math.Max(area.Top, Math.Min(top, area.Bottom - Height));
        if (b[4] == 1) WindowState = WindowState.Maximized;
    }

    private void SaveBounds()
    {
        // クイックコマンドの一覧を作るための、表示していないウィンドウは保存しない
        if (!IsLoaded) return;
        // 最大化・最小化しているときは、元の位置と大きさのほうを覚える
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return;
        App.Settings.Data.SettingsWindowBounds =
            new[] { r.Left, r.Top, r.Width, r.Height, WindowState == WindowState.Maximized ? 1.0 : 0 };
    }
}
