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
    // ───────── リーダーモード ─────────

    private bool CanRead(BrowserTab? tab) =>
        tab != null && !tab.ShowingPortal && !tab.IsSleeping && tab.WebView.CoreWebView2 is { } c && HideHost(c.PageUrl()) != null;

    private void UpdateReaderBtn()
    {
        var tab = _current;
        bool on = tab?.ReaderOn == true;
        ReaderBtn.Visibility = App.Settings.Data.ReaderShowButton && CanRead(tab) ? Visibility.Visible : Visibility.Collapsed;
        ReaderImg.Source = (System.Windows.Media.ImageSource)FindResource(on ? "IconReaderOn" : "IconReader");
        ReaderBtn.ToolTip = on ? "リーダーモードを終了 (F9 / Esc)" : "リーダーモードで表示 (F9)";
    }

    private string ReaderPrefs(CoreWebView2 core)
    {
        var host = HideHost(core.PageUrl());
        return ReaderScript.PrefsJson(App.Settings.Data, !IsStealth && host != null,
            host != null && App.Settings.Data.ReaderAutoHosts.Contains(host),
            App.ReadingList.Contains(core.PageUrl()));
    }

    private void ToggleReader(BrowserTab tab) => AsyncHandler.Run(async () =>
    {
        if (!CanRead(tab)) { StatusText.Text = "このページはリーダーモードで表示できません"; return; }
        var core = tab.WebView.CoreWebView2!;
        try
        {
            var r = await IsoWorld.EvalAsync(core, ReaderScript.Toggle(ReaderPrefs(core)));
            if (tab.WebView.CoreWebView2 != core) return;
            if (r == "\"none\"") { StatusText.Text = "このページでは、記事の本文を見つけられませんでした"; return; }
            tab.ReaderOn = r == "\"on\"";
            if (tab == _current) UpdateReaderBtn();
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.Reader.ToggleReader", ignoredEx1); }
    }, "MainWindow.ToggleReader");

    /// <summary>
    /// 読み込みが終わったところで、リーダーモードに切り替える。対象は次の2つ
    ///  ・「常にリーダーモードで開く」にしたサイト
    ///  ・「あとで読む」から「リーダーモードで開く」で開いたタブ（自分で選んだので、本文の判定をゆるくして、1回だけ行う）
    /// </summary>
    private void AutoReader(BrowserTab tab, CoreWebView2 core) => AsyncHandler.Run(async () =>
    {
        try
        {
            bool forced = tab.ReaderOnLoad;
            tab.ReaderOnLoad = false;   // 1回だけ
            if (tab.ReaderOn || !CanRead(tab) || tab.WebView.CoreWebView2 != core) return;
            var host = HideHost(core.PageUrl());
            if (host == null) return;
            if (!forced && !App.Settings.Data.ReaderAutoHosts.Contains(host)) return;

            // JavaScript で本文を描くページは、読み込み完了の直後だと本文がまだ無いことがあるので、forced のときだけ少し待って1回やり直す
            for (int attempt = 0; attempt < (forced ? 2 : 1); attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(1500);
                    if (tab.ReaderOn || tab.WebView.CoreWebView2 != core || !CanRead(tab)) return;
                }
                var r = await IsoWorld.EvalAsync(core, ReaderScript.Open(ReaderPrefs(core), !forced));
                if (tab.WebView.CoreWebView2 != core) return;
                if (r == "\"on\"")
                {
                    tab.ReaderOn = true;
                    if (tab == _current) UpdateReaderBtn();
                    return;
                }
            }
            if (forced && tab == _current) StatusText.Text = "このページでは記事の本文を見つけられなかったので、通常の表示のままです";
        }
        catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.Reader.AutoReader", ignoredEx2); }
    }, "MainWindow.AutoReader");

    /// <summary>環境設定の変更を、表示中のリーダーモードへすぐに反映する</summary>
    internal void ApplyReaderSettings()
    {
        foreach (var tab in _tabs)
        {
            if (!tab.ReaderOn || tab.WebView.CoreWebView2 is not { } core) continue;
            try { _ = IsoWorld.EvalAsync(core, ReaderScript.Update(ReaderPrefs(core))); } catch (Exception ignoredEx3) { Program.LogIgnored("MainWindow.Reader.ApplyReaderSettings", ignoredEx3); }
        }
        UpdateReaderBtn();
    }

    private void Reader_Click(object s, RoutedEventArgs e)
    {
        if (_current != null) ToggleReader(_current);
    }

    private void Security_Click(object s, RoutedEventArgs e)
    {
        var origin = CurrentSiteOrigin();
        var cm = new ContextMenu { PlacementTarget = (UIElement)s, Placement = PlacementMode.Bottom, Style = (Style)FindResource("NcContextMenu") };
        var site = new MenuItem { Header = "このサイトの権限・設定...", IsEnabled = origin != null };
        site.Click += (_, _) => SiteSettingsWindow.ShowWindow(this, origin);
        var props = new MenuItem { Header = "ページのプロパティ" };
        props.Click += (_, _) => PageProps_Click(s, e);
        cm.Items.Add(site);
        cm.Items.Add(props);
        cm.IsOpen = true;
    }

    private void Star_Click(object s, RoutedEventArgs e)
    {
        var src = CurrentPageUrl();
        if (src == null) return;
        int idx = App.Favorites.Items.ToList().FindIndex(f => f.Url == src);
        if (idx < 0)
        {
            AddFavorite_Click(s, e);
        }
        else if (RetroMessage.Show(this, "このページをお気に入りから削除しますか？", "お気に入り", true))
        {
            App.Favorites.RemoveAt(idx);
            StatusText.Text = "お気に入りから削除しました";
        }
    }
}
