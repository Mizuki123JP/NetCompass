using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 多段タブ ─────────

    private TabRowPanel? _tabPanel;

    private Button CreateNewTabButton()
    {
        var btn = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Width = 26,
            Height = 22,
            FontSize = 12,
            ToolTip = "新しいタブ (Ctrl+T)",
            Content = new System.Windows.Controls.Image
            {
                Style = (Style)FindResource("IconImg"),
                Width = 16,
                Height = 16,
            },
        };
        btn.SetResourceReference(MarginProperty, "NcNewTabMargin");
        // テーマを切り替えたときに、アイコンも切り替わるようにする
        ((System.Windows.Controls.Image)btn.Content).SetResourceReference(System.Windows.Controls.Image.SourceProperty, "IconNewTab");
        btn.Click += NewTab_Click;
        return btn;
    }

    private void TabPanel_Loaded(object s, RoutedEventArgs e)
    {
        _tabPanel = (TabRowPanel)s;
        ApplyTabSettings();
    }

    /// <summary>環境設定の多段タブの項目を、タブバーに反映する</summary>
    public void ApplyTabSettings()
    {
        if (_tabPanel == null) return;
        var d = App.Settings.Data;
        _tabPanel.MaxRows = d.MaxTabRows;
        _tabPanel.TabWidth = d.TabWidth;
        _tabPanel.TabMinWidth = d.TabMinWidth;
        _tabPanel.Stretch = d.StretchTabs;
        _tabPanel.SelectedRowToBottom = d.SelectedRowToBottom;
        _tabPanel.MultiRow = d.MultiRowTabs;   // 最後に切り替える（上の値をそろえてから配置し直すため）
        _tabPanel.EnsureSelectedVisible();
    }

    // 段数が上限を超えているとき、タブバー上のマウスホイールで段を切り替える
    private void TabBar_MouseWheel(object s, MouseWheelEventArgs e)
    {
        if (_tabPanel == null || !_tabPanel.MultiRow) return;
        if (_tabPanel.ScrollRows(e.Delta > 0 ? -1 : 1)) e.Handled = true;
    }

    // ───────── タブ操作 ─────────

    // Stealth ウィンドウの新しいタブは、環境設定に関わらず案内ページ（ホームページを開いて足跡を残さない）
    private string NewTabTarget => IsStealth ? StealthPage.Marker : App.Settings.NewTabTarget;
    private void NewTab_Click(object s, RoutedEventArgs e) => _ = AddTabAsync(NewTabTarget);
    private void NewWindow_Click(object s, RoutedEventArgs e) => new MainWindow().Show();
    private void NewStealth_Click(object s, RoutedEventArgs e) => new MainWindow(true).Show();
    private void CloseTab_Click(object s, RoutedEventArgs e) { if (_current != null) CloseTab(_current); }

    private void ReopenTab_Click(object s, RoutedEventArgs e)
    {
        if (_closed.Count == 0) return;
        var closed = _closed[0];
        _closed.RemoveAt(0);
        _ = AddTabAsync(closed.Url, restore: closed);
    }

    private void Tab_MouseDown(object s, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not BrowserTab tab) return;
        // ダブルクリックで閉じる（環境設定でオンのときだけ。ピン留め・保護中のタブは閉じない）
        if (e.ClickCount == 2 && App.Settings.Data.DoubleClickCloseTab)
        {
            e.Handled = true;
            _tabDragTab = null;   // 閉じるタブを、ドラッグの対象に残さない
            if (!tab.IsPinned && !tab.IsProtected) Dispatcher.BeginInvoke(new Action(() => { if (_tabs.Contains(tab)) CloseTab(tab); }));
            return;
        }
        Select(tab);
    }
    private void TabClose_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is BrowserTab tab) CloseTab(tab);
        e.Handled = true;
    }

    // ───────── タブの右クリックメニュー / 中クリック ─────────

    private static BrowserTab? TabFromMenu(object s)
    {
        // サブメニューの中の項目は、親が ContextMenu ではなく MenuItem なので、ContextMenu まで親をたどる
        DependencyObject? d = s as MenuItem;
        while (d is MenuItem mi) d = mi.Parent;
        return (d as ContextMenu)?.PlacementTarget is FrameworkElement fe ? fe.DataContext as BrowserTab : null;
    }

    /// <summary>タブのスピーカーをクリックしたとき：ミュートの切り替え（タブの選択は変えない）</summary>
    private void TabSpeaker_MouseDown(object s, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is BrowserTab tab) ToggleMute(tab);
        e.Handled = true;
    }

    private void TabMute_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab != null) ToggleMute(tab);
    }

    private void ToggleMute(BrowserTab tab)
    {
        bool mute = !tab.IsMuted;
        tab.IsMuted = mute;   // 休止中のタブでも覚えておく（再開したときに反映される）
        var core = tab.WebView.CoreWebView2;
        if (core != null) { try { core.IsMuted = mute; } catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.TabBar.ToggleMute", ignoredEx1); } }
        StatusText.Text = mute ? "このタブの音をミュートしました" : "ミュートを解除しました";
    }

    private void TabProtect_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab == null) return;
        if (tab.IsPinned) { StatusText.Text = "ピン留めされたタブは自動的に保護されていて、保護は解除できません"; return; }
        tab.IsProtected = !tab.IsProtected;
        StatusText.Text = tab.IsProtected ? "タブを保護しました" : "タブの保護を解除しました";
        SaveSession();
    }

    // ───────── タブのピン留め ─────────

    private void TabPin_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        if (tab == null) return;
        if (IsStealth) { StatusText.Text = "Stealth ウィンドウでは、タブをピン留めできません"; return; }
        if (tab.IsPinned)
        {
            int pinned = PinnedCount;
            tab.IsPinned = false;
            int from = _tabs.IndexOf(tab);
            if (from >= 0 && from != pinned - 1) _tabs.Move(from, pinned - 1);   // ピン留めの列のすぐ右（通常のタブの先頭）へ
            StatusText.Text = "ピン留めを外しました";
        }
        else
        {
            int from = _tabs.IndexOf(tab);
            int pinned = PinnedCount;
            tab.Group = null;   // ピン留めしたタブはグループに入れない
            tab.IsPinned = true;
            if (from >= 0 && from != pinned) _tabs.Move(from, pinned);   // ピン留めの列の末尾（左端）へ
            StatusText.Text = "タブをピン留めしました";
        }
        RefreshGroups();
        _tabPanel?.InvalidateMeasure();
        _tabPanel?.EnsureSelectedVisible();
        SaveSession();
    }

    /// <summary>タブの右クリックメニューを開くとき、ピン留めの状態に合わせて項目を整える</summary>
    private void TabMenu_Opened(object s, RoutedEventArgs e)
    {
        if (s is not ContextMenu { PlacementTarget: FrameworkElement { DataContext: BrowserTab tab } } menu) return;
        void Walk(ItemCollection items)
        {
            foreach (var item in items.OfType<MenuItem>())
            {
                switch (item.Tag as string)
                {
                    case "pin":
                        item.Header = tab.IsPinned ? "ピン留めを外す(_N)" : "タブをピン留め(_N)";
                        item.IsEnabled = !IsStealth;
                        break;
                    case "protect":
                        item.IsEnabled = !tab.IsPinned;   // ピン留め中は、保護を解除できない
                        break;
                    case "autorefresh":
                        BuildAutoRefreshMenu(item, tab);
                        break;
                    case "group":
                        BuildGroupMenu(item, tab);
                        break;
                    case "miniview":
                    case "miniviewvideo":
                        item.IsEnabled = !tab.IsPinned;
                        break;
                    case "movewindow":
                        item.IsEnabled = MoveTabBlockReason(tab) == null;
                        break;
                    case "sleephist":
                        BuildSleepHistoryMenu(item, tab);   // 休止前に控えた履歴があるときだけ出す
                        break;
                }
                // 「休止」などのサブメニューの中の項目も整える（「タブグループ」「休止前の戻る履歴」は、上で中身を作るので入らない）
                if (item.HasItems && (item.Tag as string) is not ("group" or "sleephist" or "autorefresh")) Walk(item.Items);
            }
        }
        Walk(menu.Items);
    }

    // ───────── タブのドラッグ並べ替え ─────────

    private Point _tabDragStart;
    private BrowserTab? _tabDragTab;

    private static bool IsInButton(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is System.Windows.Controls.Button) return true;
            d = d is System.Windows.Media.Visual || d is System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }
}
