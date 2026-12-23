using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NetCompass;

/// <summary>タブの自動更新（タブの右クリックメニュー）。NetCompass を終了すると解除される</summary>
public partial class MainWindow : Window
{
    private static void BuildAutoRefreshMenu(MenuItem parent, BrowserTab tab)
    {
        var choices = new (int Seconds, string Label)[] { (0, "しない"), (30, "30秒ごと"), (60, "1分ごと"), (300, "5分ごと"), (900, "15分ごと") };
        parent.Items.Clear();
        foreach (var (seconds, label) in choices)
        {
            var item = new MenuItem { Header = label, IsChecked = tab.AutoRefreshSeconds == seconds };
            item.Click += (_, _) => SetAutoRefresh(tab, seconds);
            parent.Items.Add(item);
        }
    }

    private static void SetAutoRefresh(BrowserTab tab, int seconds)
    {
        tab.AutoRefreshTimer?.Stop();
        tab.AutoRefreshTimer = null;
        tab.AutoRefreshSeconds = seconds;
        if (seconds <= 0) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            // MiniView に出している間は、タブ一覧に無くても解除せず、再読み込みだけ見送る（戻すと再開する）
            if (tab.InMiniView) return;
            // タブが閉じられた（どのウィンドウにも無い）ら止める
            var owner = tab.HostWindow;
            if (owner == null || !owner.IsLoaded || !owner._tabs.Contains(tab)) { SetAutoRefresh(tab, 0); return; }
            // 休止中・読み込み中は見送る
            if (tab.IsSleeping || tab.IsLoading) return;
            owner.ReloadTab(tab);
        };
        tab.AutoRefreshTimer = timer;
        timer.Start();
    }
}
