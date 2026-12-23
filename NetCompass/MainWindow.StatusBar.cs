using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetCompass;

// ステータスバーの出し方（常に表示 / 必要な時だけ / 隠す）。
// 「必要な時だけ」は、バーを出し入れするとページが上下に動くので、ページの左下に重ねた小さな表示（Popup）を使う
public partial class MainWindow
{
    private bool _bubbleRight;   // マウスが重なったので、右下に逃がしている

    private static string StatusBarMode => App.Settings.Data.StatusBarMode;

    private void InitStatusBarMode()
    {
        var property = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        EventHandler changed = (_, _) => UpdateStatusBubble();
        property.AddValueChanged(StatusText, changed);
        Closed += (_, _) => { property.RemoveValueChanged(StatusText, changed); StatusBubble.IsOpen = false; };
        Activated += (_, _) => UpdateStatusBubble();
        Deactivated += (_, _) => StatusBubble.IsOpen = false;   // ほかのアプリの上に残らないように
        StateChanged += (_, _) => UpdateStatusBubble();
        LocationChanged += (_, _) => UpdateStatusBubble();
        ContentHost.SizeChanged += (_, _) => UpdateStatusBubble();
        ApplyStatusBarMode();
    }

    internal void ApplyStatusBarMode()
    {
        var visibility = StatusBarMode == "Show" ? Visibility.Visible : Visibility.Collapsed;
        if (WindowStyle == WindowStyle.None) _fsSaved[StatusBarBorder] = visibility;   // 全画面を抜けたときに反映する
        else StatusBarBorder.Visibility = visibility;
        foreach (MenuItem item in StatusBarMenu.Items) item.IsChecked = (string)item.Tag == StatusBarMode;
        foreach (var t in _tabs) SyncWebStatusBar(t);
        UpdateStatusBubble();
    }

    private void StatusBarMode_Click(object s, RoutedEventArgs e)
    {
        App.Settings.Data.StatusBarMode = (string)((MenuItem)s).Tag;
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>()) w.ApplyStatusBarMode();
    }

    /// <summary>「必要な時だけ」のときは、拡大率を変えたことを左下に出す（数秒で消える）</summary>
    private void ShowZoomStatus(double zoom)
    {
        if (StatusBarMode == "Auto") StatusText.Text = $"拡大率: {(int)Math.Round(zoom * 100)}%";
    }

    private void UpdateStatusBubble()
    {
        var text = StatusText.Text;
        bool show = StatusBarMode == "Auto" && WindowStyle != WindowStyle.None && IsActive
            && WindowState != WindowState.Minimized && !string.IsNullOrEmpty(text) && text != "完了"
            && ContentHost.ActualWidth > 0;
        StatusBubble.IsOpen = false;   // 開き直すと、ウィンドウの移動や文字の長さの変化に位置が追いつく
        if (!show) { if (text == "完了") _bubbleRight = false; return; }
        StatusBubbleText.Text = text;
        StatusBubbleBorder.MaxWidth = Math.Max(120, ContentHost.ActualWidth * 0.6);
        StatusBubbleBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = StatusBubbleBorder.DesiredSize;
        StatusBubble.HorizontalOffset = _bubbleRight ? ContentHost.ActualWidth - size.Width : 0;
        StatusBubble.VerticalOffset = ContentHost.ActualHeight - size.Height;
        StatusBubble.IsOpen = true;
    }

    private void StatusBubble_MouseEnter(object s, MouseEventArgs e)
    {
        _bubbleRight = !_bubbleRight;
        UpdateStatusBubble();
    }
}
