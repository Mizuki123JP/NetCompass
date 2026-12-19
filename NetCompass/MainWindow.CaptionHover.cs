using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>
/// 最大化・元に戻すボタンにカーソルを少し置くと、すぐ下に「MiniViewで表示」の小さなメニューを出す。
/// ・ボタンを押したときの動き（最大化／元に戻す）は、これまでどおり変えない
/// ・カーソルがボタンからもメニューからも外れたら、少し待って閉じる。ウィンドウが非アクティブになったときも閉じる
/// ・ピン留め・休止中のタブなど、MiniView にできないときは、押せない表示にして理由を出す
/// </summary>
public partial class MainWindow
{
    private const double CapMenuW = 170;
    private Button? _capMaxBtn;
    private Popup? _capPopup;
    private Border? _capPanel;
    private Button? _capMiniBtn;
    private DispatcherTimer? _capShowTimer, _capWatchTimer;
    private int _capAwayTicks;

    private void InitCaptionHover() => Loaded += (_, _) => AttachCaptionHover();

    private void AttachCaptionHover()
    {
        try
        {
            if (_capMaxBtn != null) return;
            if (Template?.FindName("MaxBtn", this) is not Button max) return;
            _capMaxBtn = max;

            _capMiniBtn = new Button { Padding = new Thickness(10, 4, 10, 4), HorizontalContentAlignment = HorizontalAlignment.Left };
            _capMiniBtn.SetResourceReference(StyleProperty, "DialogButton");
            _capMiniBtn.Margin = new Thickness(0);
            _capMiniBtn.Click += (_, _) =>
            {
                CloseCaptionPopup();
                if (_current != null) OpenMiniView(_current);
            };
            _capPanel = new Border { Width = CapMenuW, BorderThickness = new Thickness(1), Padding = new Thickness(3), Child = _capMiniBtn };
            _capPanel.SetResourceReference(Border.BackgroundProperty, "C_EEF2F8");
            _capPanel.SetResourceReference(Border.BorderBrushProperty, "C_7F8FA9");

            _capPopup = new Popup
            {
                Child = _capPanel, PlacementTarget = max, Placement = PlacementMode.Bottom,
                HorizontalOffset = 0, VerticalOffset = 0, StaysOpen = true, AllowsTransparency = false,
            };

            _capShowTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _capShowTimer.Tick += (_, _) => { _capShowTimer!.Stop(); if (max.IsMouseOver) ShowCaptionPopup(); };
            _capWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _capWatchTimer.Tick += (_, _) => WatchCaptionPopup();

            max.MouseEnter += (_, _) => { if (_capPopup is { IsOpen: false }) _capShowTimer!.Start(); };
            max.MouseLeave += (_, _) => _capShowTimer?.Stop();
            max.Click += (_, _) => CloseCaptionPopup();   // 押したときは、これまでどおり最大化／元に戻すだけにする
            Deactivated += (_, _) => CloseCaptionPopup();
            StateChanged += (_, _) => CloseCaptionPopup();
            Closed += (_, _) => { CloseCaptionPopup(); _capShowTimer?.Stop(); };
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.CaptionHover.Attach", ex); }
    }

    private void ShowCaptionPopup()
    {
        try
        {
            if (_capPopup == null || _capMaxBtn == null || _capMiniBtn == null || !IsActive) return;
            var tab = _current;
            string? why = tab == null ? "表示するタブがありません"
                : tab.IsPinned ? "ピン留めされたタブは表示できません"
                : tab.IsSleeping || tab.Initializing || tab.WebView.CoreWebView2 == null ? "休止中・準備中のタブは表示できません"
                : null;
            _capMiniBtn.Content = "MiniViewで表示";
            _capMiniBtn.IsEnabled = why == null;
            _capMiniBtn.ToolTip = why;
            _capPopup.HorizontalOffset = _capMaxBtn.ActualWidth - CapMenuW;   // 右端をボタンにそろえる
            _capAwayTicks = 0;
            _capPopup.IsOpen = true;
            _capWatchTimer?.Start();
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.CaptionHover.Show", ex); }
    }

    /// <summary>カーソルがボタンにもメニューにも無い状態が続いたら閉じる（ボタンとメニューの間を渡る間は閉じない）</summary>
    private void WatchCaptionPopup()
    {
        if (_capPopup is not { IsOpen: true }) { _capWatchTimer?.Stop(); return; }
        bool over = (_capMaxBtn?.IsMouseOver ?? false) || (_capPanel?.IsMouseOver ?? false);
        _capAwayTicks = over ? 0 : _capAwayTicks + 1;
        if (_capAwayTicks >= 2) CloseCaptionPopup();
    }

    private void CloseCaptionPopup()
    {
        _capShowTimer?.Stop();
        _capWatchTimer?.Stop();
        if (_capPopup is { IsOpen: true }) _capPopup.IsOpen = false;
    }
}
