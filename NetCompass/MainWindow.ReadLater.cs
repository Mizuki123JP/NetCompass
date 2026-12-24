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
    // ───────── あとで読む（リーディングリスト。お気に入りとは別に管理する） ─────────

    internal static string ReadLaterMessage(ReadingAddResult r) => r switch
    {
        ReadingAddResult.Added => "あとで読むリストに追加しました",
        ReadingAddResult.Exists => "すでに、あとで読むリストに入っています",
        ReadingAddResult.Requeued => "既読だったページを、未読に戻しました",
        _ => "このページは、あとで読むリストに追加できません（http / https のページだけ追加できます）",
    };

    /// <summary>アドレスバーの「あとで読む」ボタン：http / https のページだけに出し、登録済みなら印を変える</summary>
    private void UpdateReadLaterBtn()
    {
        var url = CurrentPageUrl();
        bool ok = ReadingListStore.IsSupported(url);
        ReadLaterBtn.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        if (!ok) return;
        bool on = App.ReadingList.Contains(url);
        ReadLaterImg.Source = (System.Windows.Media.ImageSource)FindResource(on ? "IconReadLaterOn" : "IconReadLater");
        ReadLaterBtn.ToolTip = on ? "あとで読むリストに登録済み（クリックで操作）" : "あとで読む (Ctrl+Shift+D)";
    }

    /// <summary>リストが変わったとき：ボタンの印と、開いているリーダーモードのボタンを合わせる（別ウィンドウ・リスト画面での変更も含む）</summary>
    private void OnReadingListChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdateReadLaterBtn();
        // メニューを開いたまま項目を削除・既読にしたとき、並びをその場で合わせる（閉じて開き直さなくても反映される）
        if (ReadLaterMenu.IsSubmenuOpen)
            Dispatcher.BeginInvoke(new Action(() => { if (ReadLaterMenu.IsSubmenuOpen) RebuildReadLaterMenuItems(); }), DispatcherPriority.Background);
        foreach (var tab in _tabs)
        {
            if (!tab.ReaderOn || tab.IsSleeping || tab.WebView.CoreWebView2 is not { } core) continue;
            try { PushReaderLater(core, null); } catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.ReadLater.OnReadingListChanged", ignoredEx1); }
        }
    }

    /// <summary>リーダーモードの「あとで読む」ボタンの状態（と、出すメッセージ）を、ページ側へ送る</summary>
    private static void PushReaderLater(CoreWebView2 core, string? toast)
    {
        bool on = App.ReadingList.Contains(core.PageUrl());
        string js = "window.__ncReader&&window.__ncReader.setLater(" + (on ? "true" : "false")
            + (toast == null ? "" : "," + System.Text.Json.JsonSerializer.Serialize(toast)) + ");";
        _ = IsoWorld.EvalAsync(core, js);
    }

    /// <summary>リーダーモードのボタン：入っていなければ追加、入っていれば外す</summary>
    private void ToggleReadLaterFromReader(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.WebView.CoreWebView2 != core) return;
        var url = core.PageUrl();
        string msg;
        if (App.ReadingList.Contains(url))
        {
            App.ReadingList.Remove(url);
            msg = "あとで読むリストから外しました";
        }
        else msg = ReadLaterMessage(App.ReadingList.Add(tab.Title, url));
        PushReaderLater(core, msg);
        if (tab == _current) StatusText.Text = msg;
    }

    /// <summary>メニュー・Ctrl+Shift+D：表示中のページを、あとで読むリストへ追加する</summary>
    private void ReadLaterAdd_Click(object s, RoutedEventArgs e)
    {
        var tab = _current;
        var url = CurrentPageUrl();
        if (tab == null || url == null) { StatusText.Text = ReadLaterMessage(ReadingAddResult.Invalid); return; }
        StatusText.Text = ReadLaterMessage(App.ReadingList.Add(tab.Title, url));
    }

    /// <summary>アドレスバーのボタン：未登録なら追加、登録済みなら「既読にする／削除」などのメニューを出す</summary>
    private void ReadLater_Click(object s, RoutedEventArgs e)
    {
        var url = CurrentPageUrl();
        if (url == null) return;
        var item = App.ReadingList.Find(url);
        if (item == null) { ReadLaterAdd_Click(s, e); return; }

        var cm = new ContextMenu { PlacementTarget = (UIElement)s, Placement = PlacementMode.Bottom, Style = (Style)FindResource("NcContextMenu") };
        var toggle = new MenuItem { Header = item.Read ? "未読に戻す" : "既読にする" };
        toggle.Click += (_, _) => App.ReadingList.SetRead(url, !item.Read);
        var del = new MenuItem { Header = "リストから削除" };
        del.Click += (_, _) => { App.ReadingList.Remove(url); StatusText.Text = "あとで読むリストから外しました"; };
        var list = new MenuItem { Header = "あとで読むリストを表示..." };
        list.Click += (_, _) => ReadingList_Click(s, e);
        cm.Items.Add(toggle);
        cm.Items.Add(del);
        cm.Items.Add(new Separator());
        cm.Items.Add(list);
        cm.IsOpen = true;
    }

    private void ReadingList_Click(object s, RoutedEventArgs e)
        => ReadingListWindow.ShowWindow(this, OpenReadingItems, OpenInBackgroundTab);

    /// <summary>既読にしたものだけを並べた状態で、あとで読むリストを開く（既読にしても消えず、ここからいつでも見返せる）</summary>
    private void ReadingArchive_Click(object s, RoutedEventArgs e)
        => ReadingListWindow.ShowWindow(this, OpenReadingItems, OpenInBackgroundTab, archive: true);

    /// <summary>リストの項目を、順番に新しいタブで開く。reader=true なら、読み込みが終わったところでリーダーモードにする</summary>
    private void OpenReadingItems(IReadOnlyList<string> urls, bool reader)
        => _ = OpenReadingItemsAsync(urls, reader);

    private async Task OpenReadingItemsAsync(IReadOnlyList<string> urls, bool reader)
    {
        foreach (var u in urls) await AddTabAsync(u, null, reader);
    }

    /// <summary>メニューを開いたとき、新しい未読を最大10件並べる（クリックで新しいタブに開いて、既読にする）</summary>
    private void ReadLaterMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, ReadLaterMenu)) return;
        RebuildReadLaterMenuItems();
    }

    /// <summary>メニューに並べる未読の項目を作り直す（開いたとき、と、開いたままリストが変わったとき）</summary>
    private void RebuildReadLaterMenuItems()
    {
        for (int i = ReadLaterMenu.Items.Count - 1; i >= 0; i--)
            if (ReadLaterMenu.Items[i] is FrameworkElement fe && (fe.Tag as string) == "dyn")
                ReadLaterMenu.Items.RemoveAt(i);

        var unread = App.ReadingList.Items.Where(x => !x.Read).ToList();
        if (unread.Count == 0)
        {
            ReadLaterMenu.Items.Add(new MenuItem { Header = "（未読はありません）", IsEnabled = false, Tag = "dyn" });
            return;
        }
        foreach (var it in unread.Take(10))
        {
            var mi = new MenuItem { Header = it.Title.Replace("_", "__"), Tag = "dyn", ToolTip = UrlHelper.ToDisplay(it.Url) };
            if (SiteIcons.Get(it.Url) is { } icon) mi.Icon = new Image { Source = icon, Width = 14, Height = 14 };
            var url = it.Url;
            mi.Click += (_, _) => { OpenReadingItems(new[] { url }, false); App.ReadingList.SetRead(url, true); };
            mi.PreviewMouseRightButtonUp += (_, ev) => { ev.Handled = true; ShowReadLaterItemMenu(mi, url); };
            ReadLaterMenu.Items.Add(mi);
        }
        if (unread.Count > 10)
            ReadLaterMenu.Items.Add(new MenuItem { Header = $"ほか {unread.Count - 10} 件は、リストで見る", IsEnabled = false, Tag = "dyn" });
    }

    /// <summary>メニューに並んだ「あとで読む」の項目を右クリックしたときの操作メニュー</summary>
    private void ShowReadLaterItemMenu(FrameworkElement target, string url)
    {
        var item = App.ReadingList.Find(url);
        if (item == null) return;
        var cm = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.MousePoint, Style = (Style)FindResource("NcContextMenu") };
        MenuItem Add(string header, Action act)
        {
            var m = new MenuItem { Header = header };
            m.Click += (_, _) => act();
            cm.Items.Add(m);
            return m;
        }
        Add("新しいタブで開く(_O)", () => { OpenReadingItems(new[] { url }, false); App.ReadingList.SetRead(url, true); });
        Add("リーダーモードで開く(_R)", () => { OpenReadingItems(new[] { url }, true); App.ReadingList.SetRead(url, true); });
        Add("MiniViewで開く(_I)", () => { OpenLinkInMiniView(url); App.ReadingList.SetRead(url, true); });
        Add("アドレスをコピー(_C)", () => { try { Clipboard.SetText(url); } catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.ReadLater.ShowReadLaterItemMenu", ignoredEx2); } });
        cm.Items.Add(new Separator());
        Add(item.Read ? "未読に戻す(_U)" : "既読にする(_K)", () => App.ReadingList.SetRead(url, !item.Read));
        Add("リストから削除(_D)", () => { App.ReadingList.Remove(url); StatusText.Text = "あとで読むリストから外しました"; });
        cm.IsOpen = true;
    }
}
