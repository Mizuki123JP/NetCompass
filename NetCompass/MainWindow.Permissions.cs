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
    // ───────── カメラ・マイク・位置情報などの許可 ─────────

    private static string? PermissionName(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Microphone => "マイク",
        CoreWebView2PermissionKind.Camera => "カメラ",
        CoreWebView2PermissionKind.Geolocation => "位置情報",
        CoreWebView2PermissionKind.Notifications => "通知",
        CoreWebView2PermissionKind.ClipboardRead => "クリップボードの読み取り",
        _ => null,
    };

    /// <summary>ダウンロードの開始（MiniView・ポップアップのタブも、NetCompass のダウンロード画面で管理する）。
    /// other は、MainWindow 以外（MiniView・ポップアップ）で始まったときのそのウィンドウ</summary>
    internal void OnDownloadStarting(BrowserTab tab, CoreWebView2 core, CoreWebView2DownloadStartingEventArgs e, Window? other)
    {
        Window owner = other != null ? other : this;
        e.Handled = true;       // 標準のダウンロード表示は使わず、自前のダウンロード画面で管理する
        var op = e.DownloadOperation;

        // 同じダウンロードの通知が重ねて来たとき、同じタブから同じURLが続けて要求されたときは、1件だけにする。
        // 古い項目の WebView2 は破棄されていて Op.Uri を読めないことがあるので、項目が控えた SourceUri を使う
        // （例外で途中で抜けると、Handled だけ立って一覧にも入らないままダウンロードが進んでしまう）。
        // 別のタブからの同じURLは、正当な別のダウンロードなので止めない
        string newUri = "";
        try { newUri = op.Uri ?? ""; }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.OnDownloadStarting.Uri", ex); }
        var signature = DownloadSignature(op);
        foreach (var d in App.Downloads)
        {
            if (d is WebViewDownloadItem wd && ReferenceEquals(wd.Op, op)) return;
            if (newUri.Length > 0
                && ReferenceEquals(d.StartedFrom, tab)
                && string.Equals(d.SourceUri, newUri, StringComparison.Ordinal)
                && string.Equals(d.Signature, signature, StringComparison.Ordinal)
                && (DateTime.UtcNow - d.StartedAt).TotalSeconds < 1.5)
            {
                e.Cancel = true;
                tab.LastDownloadStarted = DateTime.UtcNow;
                StatusText.Text = "同じダウンロードが続けて要求されたため、1件だけにしました";
                return;
            }
        }

        // 保存先を尋ねる間（ダイアログの表示中）に同じダウンロードの通知が重ねて来ても、1件だけにする
        lock (PendingDownloads) { if (!PendingDownloads.Add(op)) return; }

        // 保存先を尋ねるときは、イベントの中でダイアログを出さず、保留（Deferral）にして出す。
        // イベントの中で止まると、その間にタブが閉じられたときなどに、破棄済みの WebView2 を触ってしまう
        bool ask = false;
        try { ask = App.Settings.Data.AskDownloadLocation; }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.OnDownloadStarting.Ask", ex); }

        // 高速ダウンロード：大きなファイルは、複数の接続に分けて受け取れるか事前に調べる（調べている間は、保留にして待たせる）
        bool fast = FastDownloadProbe.Eligible(op, out var fastUri, out var fastTotal, out var fastMime);

        if (!ask && !fast)
        {
            FinishDownloadStart(tab, core, e, op, other, owner, false, null);
            return;
        }

        CoreWebView2Deferral? deferral = null;
        try { deferral = e.GetDeferral(); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.OnDownloadStarting.Deferral", ex); }
        if (deferral == null)
        {
            FinishDownloadStart(tab, core, e, op, other, owner, ask, null);   // 保留できないときは、従来どおりその場で処理する（高速にはしない）
            return;
        }
        tab.StartingDownloads++;   // 一覧に入るまでの間に、タブが閉じられても WebView2 を残す
        Dispatcher.BeginInvoke(new Action(() => AsyncHandler.Run(async () =>
        {
            try
            {
                FastPlan? plan = fast ? await FastDownloadProbe.ProbeAsync(core, fastUri, fastTotal, fastMime) : null;
                FinishDownloadStart(tab, core, e, op, other, owner, ask, plan);
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.OnDownloadStarting.Deferred", ex); }
            finally
            {
                tab.StartingDownloads--;
                try { deferral.Complete(); } catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.OnDownloadStarting.Complete", ex); }
            }
        }, "MainWindow.Permissions.OnDownloadStarting.Deferred")), System.Windows.Threading.DispatcherPriority.Normal);
    }

    private static readonly HashSet<CoreWebView2DownloadOperation> PendingDownloads = new();

    private static string DownloadSignature(CoreWebView2DownloadOperation op)
    {
        try { return op.ContentDisposition + "|" + op.MimeType + "|" + op.TotalBytesToReceive; }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.Signature", ex); return ""; }
    }

    /// <summary>保存先を決めて、ダウンロードの一覧に加える（OnDownloadStarting の後半）</summary>
    private void FinishDownloadStart(BrowserTab tab, CoreWebView2 core, CoreWebView2DownloadStartingEventArgs e,
        CoreWebView2DownloadOperation op, Window? other, Window owner, bool ask, FastPlan? plan)
    {
        try
        {
            // 保存先：毎回尋ねる／指定のフォルダーに保存する
            try
            {
                var cfg = App.Settings.Data;
                string name = Path.GetFileName(e.ResultFilePath);
                bool folderOk = !string.IsNullOrWhiteSpace(cfg.DownloadFolder) && Directory.Exists(cfg.DownloadFolder);
                if (ask)
                {
                    var dlg = new Microsoft.Win32.SaveFileDialog
                    {
                        Title = "ダウンロードの保存先",
                        FileName = name,
                        InitialDirectory = folderOk ? cfg.DownloadFolder : (Path.GetDirectoryName(e.ResultFilePath) ?? ""),
                    };
                    if (owner.IsVisible ? dlg.ShowDialog(owner) != true : dlg.ShowDialog() != true) { e.Cancel = true; return; }
                    e.ResultFilePath = dlg.FileName;
                }
                else if (folderOk)
                {
                    e.ResultFilePath = UniquePath(Path.Combine(cfg.DownloadFolder, name));
                }
                else if (plan != null)
                {
                    e.ResultFilePath = UniquePath(e.ResultFilePath);   // 標準の保存先は WebView2 が名前の重なりを避けてくれるが、高速ダウンロードでは自分で避ける
                }
            }
            catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.Permissions.OnDownloadStarting", ignoredEx1); }

            // どの経路で決めた保存先でも、進行中の別の項目と重なる名前は避ける
            // （相手は「名前.ncdownload」に書いているので、WebView2 や保存ダイアログからは空いて見える）
            try
            {
                if (!string.IsNullOrEmpty(e.ResultFilePath) && UsedByActiveDownload(e.ResultFilePath))
                    e.ResultFilePath = UniquePath(e.ResultFilePath);
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.Collision", ex); }

            // ダウンロード中は「名前.拡張子.ncdownload」に書き、終わったら本来の名前に戻す（途中のファイルが完成品に見えないように）。
            // 作業用の名前にできなかったときは、従来どおり本来の名前に直接書く
            string finalPath = "";
            try
            {
                var target = e.ResultFilePath;
                if (!string.IsNullOrEmpty(target))
                {
                    // 同じ名前の作業用ファイルが残っていても消さない（名前を戻せなかっただけで、中身は完成していることがある）。別の名前にする
                    if (File.Exists(target + DownloadItem.WorkExt)) target = UniquePath(target);
                    var work = target + DownloadItem.WorkExt;
                    if (plan == null) e.ResultFilePath = work;   // 高速ダウンロードでは、WebView2 には書かせない（こちらで受け取る）
                    finalPath = target;
                }
            }
            catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.WorkPath", ex); }

            tab.LastDownloadStarted = DateTime.UtcNow;
            var signature = DownloadSignature(op);   // Cancel する前に控える
            if (plan != null && finalPath.Length > 0)
            {
                // WebView2 の受信は止めて（Cancel）、同じ内容を NetCompass が複数の接続に分けて受け取る。
                // 受信は WebView2 を使わないが、Cookie の取り直しに要るので、終わるまでタブの WebView2 は残す（StartedFrom で判定）
                string srcUri = "";
                try { srcUri = op.Uri ?? ""; } catch (Exception ex) { Program.LogIgnored("MainWindow.Permissions.FastUri", ex); }
                e.Cancel = true;
                var fastItem = new FastDownloadItem(plan, finalPath, srcUri) { IsStealth = IsStealth, StartedFrom = tab, Signature = signature };
                App.Downloads.Insert(0, fastItem);
                fastItem.Start();
            }
            else
            {
                App.Downloads.Insert(0, new WebViewDownloadItem(op, finalPath) { IsStealth = IsStealth, OwnerTab = tab, StartedFrom = tab, Signature = signature });
            }
            StatusText.Text = "ダウンロードを開始しました";
            DownloadWindow.ShowWindow(other != null ? null : this);   // MiniView・ポップアップを閉じても一緒に閉じないよう、持ち主なしで開く

            // ダウンロードのために開かれた空のタブは閉じる（WebView2 は、ダウンロードが終わるまで破棄しない。CloseTab を参照）
            if (other == null && (tab.OpenedByScript || tab.CloseAfterDownload)) _ = CloseDownloadHelperTabAsync(tab, core);
        }
        finally
        {
            lock (PendingDownloads) PendingDownloads.Remove(op);
        }
    }

    /// <summary>この起動中に通知を許可したサイト（「覚える」を外した許可や、Stealth の間だけの許可も含む）</summary>
    private static readonly HashSet<string> _notifyAllowed = new();

    /// <summary>このサイトに通知を許可しているか（許可しているサイトのタブは一時停止しない）</summary>
    private static bool AllowsNotifications(string origin)
        => !App.Settings.Data.BlockNotifications
           && (SiteStore.GetPermission(origin, nameof(CoreWebView2PermissionKind.Notifications)) ?? _notifyAllowed.Contains(origin));

    internal void OnPermissionRequested(CoreWebView2PermissionRequestedEventArgs e, Window? owner)
    {
        var what = PermissionName(e.PermissionKind);
        if (what == null) return;          // それ以外は WebView2 の標準の動作に任せる

        string origin = SiteStore.OriginOf(e.Uri);
        if (origin.Length == 0) origin = e.Uri;
        string kind = e.PermissionKind.ToString();
        string sessionKey = origin + "|" + kind;
        e.Handled = true;
        e.SavesInProfile = false;          // 覚えるかどうかは NetCompass 側（サイトごとの権限・設定）で管理する

        // 証明書エラーを無視して開いているサイトは、本物とは限らないので、保存済みの許可を引き継がず、すべて断る
        if (ErrorPage.IsCertBypassed(e.Uri, false) || ErrorPage.IsCertBypassed(e.Uri, true))
        {
            e.State = CoreWebView2PermissionState.Deny;
            StatusText.Text = $"証明書エラーを無視して開いているため、{what}の利用を許可しませんでした";
            return;
        }

        // 環境設定で通知をすべてブロックしているときは、保存済みの「許可」があっても断る（保存した内容は変えないので、オフに戻せば元どおり）
        if (e.PermissionKind == CoreWebView2PermissionKind.Notifications && App.Settings.Data.BlockNotifications)
        {
            e.State = CoreWebView2PermissionState.Deny;
            return;
        }

        // 保存済みの答え（サイトごとの権限・設定）が先。Stealth では、Stealth の間だけ覚えた答えも使う
        bool? saved = SiteStore.GetPermission(origin, kind);
        if (saved == null && IsStealth && _stealthPerms.TryGetValue(sessionKey, out var sessionAnswer)) saved = sessionAnswer;
        if (saved != null)
        {
            e.State = saved.Value ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            if (saved.Value && e.PermissionKind == CoreWebView2PermissionKind.Notifications) _notifyAllowed.Add(origin);
            return;
        }

        var deferral = e.GetDeferral();
        Dispatcher.InvokeAsync(() =>
        {
            // 途中で例外が起きても（持ち主のウィンドウが閉じた・タブの WebView2 が破棄された など）、
            // 必ず答えを返して保留（Deferral）を終える。終えないと、ページの許可の要求が待ったままになる
            try
            {
                var dialogOwner = owner is { IsLoaded: true } ? owner : (IsLoaded ? this : null);
                var dlg = new PermissionWindow(origin, what, IsStealth);
                if (dialogOwner != null) dlg.Owner = dialogOwner;
                dlg.ShowDialog();
                e.State = dlg.Allowed ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                if (dlg.Allowed && e.PermissionKind == CoreWebView2PermissionKind.Notifications) _notifyAllowed.Add(origin);
                if (dlg.Answered && dlg.Remember)
                {
                    if (IsStealth) _stealthPerms[sessionKey] = dlg.Allowed;   // Stealth ではディスクに残さない
                    else SiteStore.SetPermission(origin, kind, dlg.Allowed);
                }
            }
            catch (Exception ex)
            {
                Program.LogIgnored("MainWindow.Permissions.OnPermissionRequested", ex);
                try { e.State = CoreWebView2PermissionState.Deny; } catch (Exception ex2) { Program.LogIgnored("MainWindow.Permissions.OnPermissionRequested.Deny", ex2); }
            }
            finally
            {
                try { deferral.Complete(); } catch (Exception ex3) { Program.LogIgnored("MainWindow.Permissions.OnPermissionRequested.Complete", ex3); }
            }
        });
    }

    // ───────── サイトごとの権限・設定 ─────────

    /// <summary>表示中のページのサイト（オリジン）。サイトの設定の対象にならないページ（案内ページ・エラー画面など）は null</summary>
    private string? CurrentSiteOrigin()
    {
        var o = SiteStore.OriginOf(CurrentPageUrl());
        return o.Length == 0 ? null : o;
    }

    private void SiteSettings_Click(object s, RoutedEventArgs e)
        => SiteSettingsWindow.ShowWindow(this, CurrentSiteOrigin());

    /// <summary>タブの右クリック：そのタブのサイトの権限・設定を開く（表示中のタブでなくてもよい。サイトの設定の対象にならないページのときは、一覧だけ開く）</summary>
    private void TabSiteSettings_Click(object s, RoutedEventArgs e)
    {
        var tab = TabFromMenu(s);
        var origin = tab == null ? null : SiteStore.OriginOf(TabUrl(tab));
        SiteSettingsWindow.ShowWindow(this, string.IsNullOrEmpty(origin) ? null : origin);
    }

    /// <summary>「Cookie の削除」など、通常のプロファイルを操作するための WebView2（通常のウィンドウのタブから探す）</summary>
    internal static CoreWebView2? FindNormalCore()
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().Where(x => !x.IsStealth))
            foreach (var t in w._tabs)
                if (!t.IsSleeping && t.WebView.CoreWebView2 != null) return t.WebView.CoreWebView2;
        return null;
    }

    // ── サイトごとの拡大率 ──
    // ・拡大率を変えると（Ctrl+±・ボタン・Ctrl+ホイール）、そのサイトの設定として覚える（既定と同じ値なら設定を消す）
    // ・別のサイトへ移ると、そのサイトの拡大率（無ければ環境設定の標準の拡大率）にする。同じサイト内の移動では変えない
    // ・NetCompass 自身が設定した拡大率は ProgrammaticZoom で見分けて、記憶し直さない

    /// <summary>ユーザーの操作ではない拡大率の変更（サイトの設定の適用など）。サイトの設定としては記憶しない</summary>
    private static void SetZoomQuiet(BrowserTab tab, double zoom)
    {
        var wv = tab.WebView;
        zoom = Math.Clamp(zoom, 0.25, 5.0);
        if (Math.Abs(wv.ZoomFactor - zoom) < 0.001) return;
        tab.ProgrammaticZoom = zoom;
        wv.ZoomFactor = zoom;
    }

    private void OnZoomChanged(BrowserTab tab, Microsoft.Web.WebView2.Wpf.WebView2 wv)
    {
        if (tab.WebView != wv) return;   // 休止で WebView2 が入れ替わったあとの通知
        double z = Math.Round(wv.ZoomFactor, 3);   // 浮動小数点の誤差を、保存する値に持ち込まない
        var programmatic = tab.ProgrammaticZoom;
        tab.ProgrammaticZoom = null;
        if (programmatic.HasValue && Math.Abs(programmatic.Value - z) < 0.001) return;   // NetCompass 自身が設定した
        if (IsStealth || string.IsNullOrEmpty(tab.ZoomOrigin)) return;                    // Stealth は記憶しない
        double standard = App.Settings.Data.DefaultZoom / 100.0;
        SiteStore.SetZoom(tab.ZoomOrigin, Math.Abs(z - standard) < 0.001 ? null : z);
    }

    /// <summary>別のサイトへ移るとき、そのサイトの拡大率にする</summary>
    private static void ApplySiteZoom(BrowserTab tab, string? uri, bool stealth)
    {
        var origin = SiteStore.OriginOf(uri);
        if (origin.Length == 0 || string.Equals(origin, tab.ZoomOrigin, StringComparison.OrdinalIgnoreCase)) return;
        tab.ZoomOrigin = origin;
        // Stealth は通常モードで覚えたサイトの拡大率を読まない（通常モードの閲覧の痕跡を見せない）。いつも標準の拡大率で始める
        SetZoomQuiet(tab, (stealth ? null : SiteStore.GetZoom(origin)) ?? App.Settings.Data.DefaultZoom / 100.0);
    }

    /// <summary>
    /// サイトごとの設定（拡大率）が管理画面で変わったとき、開いているタブにも反映する。
    /// origin が null のときは、すべてのタブ
    /// </summary>
    internal static void ApplySiteZoomToTabs(string? origin)
    {
        double standard = App.Settings.Data.DefaultZoom / 100.0;
        foreach (var w in Application.Current.Windows.OfType<MainWindow>())
            foreach (var t in w._tabs)
            {
                if (t.ZoomOrigin.Length == 0 || w.IsStealth || t.IsStealth) continue;   // Stealth はサイトごとの設定を使わない
                if (origin != null && !string.Equals(t.ZoomOrigin, origin, StringComparison.OrdinalIgnoreCase)) continue;
                var target = SiteStore.GetZoom(t.ZoomOrigin) ?? standard;
                // 休止中・準備中のタブは、まだ WebView2 が無い。再開・準備が終わったときに使う拡大率を差し替えておく
                if (t.IsSleeping || t.WebView.CoreWebView2 == null) { t.SavedZoom = target; continue; }
                SetZoomQuiet(t, target);
            }
    }

    private void ClearData_Click(object s, RoutedEventArgs e)
        => SubWindow.Open(new ClearDataWindow(_current?.WebView.CoreWebView2) { Owner = this });
}
