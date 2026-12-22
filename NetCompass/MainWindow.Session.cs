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
    // ───────── セッション（開いていたタブの保存と復元） ─────────

    private static bool _sessionHandled;
    private static bool _exiting;   // 終了処理中（全ウィンドウ分を保存したあと）。閉じていく途中の状態で上書きしない
    private readonly bool _empty;
    private bool _restoring;
    private bool _windowClosed;   // このウィンドウが閉じられたあと（待っていた処理が戻ってきたときの確認用）

    /// <summary>
    /// ウィンドウをすべて閉じて通知領域に残ったあと、次に開くウィンドウが、起動したときと同じように前回のタブを復元できるようにする
    /// （復元は「最初のウィンドウだけ」の決まりなので、その印と、「終了時に削除」する設定の実行済みの印を戻す）
    /// </summary>
    internal static void PrepareReopen()
    {
        _sessionHandled = false;
        _startupClean = null;
    }

    /// <summary>
    /// アプリを終了する直前（Shutdown の前）に呼ぶ。全ウィンドウのタブをいちど保存し、そのあとの保存を止める。
    /// Shutdown はウィンドウを1つずつ閉じるため、止めないと、最後に閉じたウィンドウのタブだけが残る
    /// </summary>
    internal static void SaveAllForExit()
    {
        if (_exiting) return;
        try { Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => !w.IsStealth && (MiniViewWindow.NormalTabs().Count > 0 || (!w.IsHiddenHost && w._tabs.Count > 0)))?.SaveSession(); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.SaveAllForExit", ex); }
        _exiting = true;
    }

    /// <summary>終了が取り消されたので、ふだんの保存に戻す</summary>
    internal static void CancelExit() => _exiting = false;

    private async Task StartupAsync()
    {
        if (_empty) return;   // MiniView から戻すタブを受け取るためだけに開いたウィンドウ
        // Stealth ウィンドウは、前回のタブの復元もコマンドラインの引数も受け取らない（案内ページか、渡されたURLだけを開く）
        if (IsStealth)
        {
            await AddTabAsync(string.IsNullOrEmpty(_initialUrl) ? StealthPage.Marker : _initialUrl);
            return;
        }

        SessionData? data = null;
        bool onlyPinned = false;
        TabSet? startupSet = null;
        if (!_sessionHandled)
        {
            _sessionHandled = true;
            data = SessionStore.Load();
            SessionBackup.BackupPrevious(data);   // 前回終了時のタブの状態を、世代バックアップに残す（このあと data は加工されるので先に）
            SessionBackup.StartAuto();
            var ss = App.Settings.Data.StartupTabSet;
            if (!string.IsNullOrEmpty(ss) && TabSetStore.Find(ss) is { Items.Count: > 0 } found) startupSet = found;
            // 「起動時に開くタブセット」を指定しているときは、前回のタブの復元の代わりに、そのタブセットで始める
            // タブセットで始めるときも、「前回のタブを復元する」がオフのときも、ピン留めしたタブだけは必ず復元する
            if (data != null && (startupSet != null || !App.Settings.Data.RestoreSession))
            {
                data = OnlyPinned(data);
                onlyPinned = true;
            }
        }
        // コマンドラインで渡されたURL・ファイル（既定のブラウザーとして開かれたときなど）
        var targets = App.TakeStartupTargets();

        bool restored = false;
        if (data != null && data.Urls.Count > 0)
        {
            _restoring = true;
            try
            {
                // 選んでいたタブだけ読み込み、ほかは休止状態で並べる（起動が速く、メモリも使わない。選ぶと読み込む）
                bool lazy = App.Settings.Data.LazyRestore;
                int sel = onlyPinned ? -1 : Math.Clamp(data.Selected, 0, data.Urls.Count - 1);
                // 保存した番号（Pinned・Protected・グループ・選んでいたタブ）は、保存したときの並びの番号。
                // 開けなかったタブがあっても、別のタブに付かないよう、番号ごとに実際に作られたタブを控えておく
                var tabAt = new BrowserTab?[data.Urls.Count];
                for (int i = 0; i < data.Urls.Count; i++)
                {
                    var before = _tabs.ToHashSet();
                    try
                    {
                        if (lazy && i != sel)
                            AddSleepingTab(data.Urls[i], i < data.Titles.Count ? data.Titles[i] : null);
                        else
                            await AddTabAsync(data.Urls[i]);
                    }
                    catch (Exception ex) { Program.LogIgnored("MainWindow.Session.Restore", ex); }   // 1つ開けなくても、残りは復元する
                    tabAt[i] = _tabs.FirstOrDefault(t => !before.Contains(t));
                }
                for (int i = 0; i < tabAt.Length; i++)
                {
                    if (tabAt[i] is not { } rt) continue;
                    rt.IsNavLocked = data.NavLocked.Contains(i);
                    if (rt.WebView.CoreWebView2 is { } lockCore) ApplyNavLock(rt, lockCore);
                    rt.IsProtected = data.Protected.Contains(i);
                    rt.IsPinned = data.Pinned.Contains(i);   // 保護の状態を入れたあとにピン留め（解除時に元へ戻せるように）
                    rt.PinSetUrl = data.PinSources.GetValueOrDefault(i);
                }
                BrowserTab? selTab = null;
                if (!onlyPinned && _tabs.Count > 0)
                {
                    int si = Math.Clamp(sel, 0, tabAt.Length - 1);
                    // 選んでいたタブが開けなかったときは、近くのタブにする
                    selTab = tabAt.Skip(si).FirstOrDefault(t => t != null) ?? tabAt.Take(si).LastOrDefault(t => t != null) ?? _tabs[0];
                }
                if (!onlyPinned) RestoreGroups(data, tabAt);
                NormalizePinnedOrder();
                NormalizeGroupOrder();
                RefreshGroups();
                if (selTab != null) Select(selTab);
                restored = !onlyPinned;   // ピン留めだけ復元したときは、ふだんどおりホームページも開く
            }
            finally { _restoring = false; }
            SaveSession();
        }

        // 渡されたものがあれば、それを新しいタブで開く（前回のタブがあれば、その後ろに足す）
        bool openedSet = false;
        if (startupSet != null)
        {
            int pinnedOnly = _tabs.Count;   // 先に復元したピン留めタブの数
            openedSet = await OpenTabSetAsync(startupSet, false, skipOpenPinned: true) || _tabs.Count > pinnedOnly;
        }
        if (targets.Count > 0) await OpenTargetsAsync(targets);
        else if (!restored && !openedSet) await AddTabAsync(App.Settings.Data.HomeUrl);
        if (_current == null && _tabs.Count > 0 && !_windowClosed) Select(_tabs[0]);   // ピン留めだけが並んだときも、どれかを選ぶ

        // 読み込めなかったデータファイルがあれば、別名で取っておいたことを1回だけ知らせる（JsonFile.cs）
        var setAside = JsonFile.TakeQuarantined();
        if (setAside.Count > 0)
            RetroMessage.Show(this,
                "次のデータファイルを読み込めなかったため、初期の状態で起動しました。\n"
                + "元のファイルは、同じフォルダーに「.bad-日時」を付けた名前で残してあります。\n\n"
                + string.Join("\n", setAside.Select(n => "・" + n)) + "\n\n" + JsonFile.Dir,
                "データを読み込めませんでした");

        // 設定・データのインポートで予約しておいた復元を、起動の最初に反映したときは、その結果を1回だけ知らせる（DataBackup.cs）
        var applied = DataBackup.TakeApplyResult();
        if (applied != null) RetroMessage.Show(this, applied, "設定・データの復元");
    }

    /// <summary>URL・ファイルを、それぞれ新しいタブで開く（最後に開いたタブが選ばれる）</summary>
    public async Task OpenTargetsAsync(IEnumerable<string> targets)
    {
        foreach (var t in targets) await AddTabAsync(t);
    }

    // 通常のウィンドウが1つだけのとき（Stealth のウィンドウは数えない。Stealth 自身は常に false）
    private bool IsOnlyWindow => !IsStealth && Application.Current.Windows.OfType<MainWindow>().Count(w => !w.IsStealth && !w.IsHiddenHost) <= 1;   // 画面に出ない入れ物のウィンドウは数えない

    /// <summary>保存されたセッションから、ピン留めしたタブだけを取り出す（復元の設定がオフのとき用）</summary>
    private static SessionData? OnlyPinned(SessionData src)
    {
        var d = new SessionData();
        foreach (int i in src.Pinned.Distinct().OrderBy(i => i))
        {
            if (i < 0 || i >= src.Urls.Count) continue;
            if (src.Protected.Contains(i)) d.Protected.Add(d.Urls.Count);
            if (src.NavLocked.Contains(i)) d.NavLocked.Add(d.Urls.Count);
            d.Pinned.Add(d.Urls.Count);
            if (src.PinSources.TryGetValue(i, out var from)) d.PinSources[d.Urls.Count] = from;
            d.Urls.Add(src.Urls[i]);
            d.Titles.Add(i < src.Titles.Count ? src.Titles[i] : "");
        }
        return d.Urls.Count > 0 ? d : null;
    }

    /// <summary>ピン留めしたタブを、いつも左端に集める（それぞれの並び順は変えない）</summary>
    private void NormalizePinnedOrder()
    {
        int pinned = 0;
        for (int i = 0; i < _tabs.Count; i++)
            if (_tabs[i].IsPinned)
            {
                if (i != pinned) _tabs.Move(i, pinned);
                pinned++;
            }
    }

    private int PinnedCount => _tabs.Count(t => t.IsPinned);

    /// <summary>
    /// いまのタブの状態を、次回の復元用に保存する。通常のウィンドウが複数あるときは、すべてのウィンドウのタブを
    /// 1つにまとめて保存する（次回は1つのウィンドウに全部を開く）。どのウィンドウから呼んでも同じ内容になる。
    /// 選んでいたタブは、最後に触ったウィンドウのもの。Stealth のタブ構成は保存しない。
    /// どれかのウィンドウが復元中（前回のタブ・タブセットを開いている途中）のときは、途中の状態を保存しない
    /// </summary>
    private void SaveSession()
    {
        if (_exiting || IsStealth || _restoring) return;
        var miniTabs = MiniViewWindow.NormalTabs();
        if ((IsHiddenHost || _tabs.Count == 0) && miniTabs.Count == 0) return;
        var wins = Application.Current.Windows.OfType<MainWindow>().Where(w => !w.IsStealth && !w.IsHiddenHost && w._tabs.Count > 0).ToList();
        if (!wins.Contains(this)) wins.Add(this);
        if (wins.Any(w => w._restoring)) return;

        var selWin = _activationOrder.LastOrDefault(w => wins.Contains(w)) ?? this;
        var data = new SessionData();
        foreach (var w in wins) w.AppendTabsTo(data, w == selWin);
        // MiniView に出しているタブも保存する（次回は普通のタブとして戻る）
        foreach (var t in miniTabs)
        {
            var url = TabUrl(t);
            if (string.IsNullOrEmpty(url) || url == "about:blank" || url.StartsWith("data:")) continue;
            if (t.ProtectedBeforePin) data.Protected.Add(data.Urls.Count);
            if (t.IsPinned) data.Pinned.Add(data.Urls.Count);
            if (t.IsPinned && t.PinSetUrl != null) data.PinSources[data.Urls.Count] = t.PinSetUrl;
            if (t.IsNavLocked) data.NavLocked.Add(data.Urls.Count);
            data.Urls.Add(url);
            data.Titles.Add(t.Title);
        }
        SessionStore.Save(data);
    }

    /// <summary>このウィンドウのタブを、保存用のデータの後ろに足す（グループの番号付けは、ウィンドウをまたいでも続けて行う）</summary>
    private void AppendTabsTo(SessionData data, bool isSelectedWindow)
    {
        int lastSaved = -1;          // このウィンドウで、ここまでに保存したタブの番号
        bool selectedSkipped = false;   // 選んでいるタブが保存の対象外（新しいタブ・エラー画面など）だったとき、近くのタブを選んだことにする
        foreach (var t in _tabs)
        {
            var url = TabUrl(t);
            if (string.IsNullOrEmpty(url) || url == "about:blank" || url.StartsWith("data:"))
            {
                if (isSelectedWindow && t == _current) selectedSkipped = true;
                continue;
            }
            if (isSelectedWindow && (t == _current || selectedSkipped)) { data.Selected = data.Urls.Count; selectedSkipped = false; }
            lastSaved = data.Urls.Count;
            if (t.ProtectedBeforePin) data.Protected.Add(data.Urls.Count);
            if (t.IsPinned) data.Pinned.Add(data.Urls.Count);
            if (t.IsPinned && t.PinSetUrl != null) data.PinSources[data.Urls.Count] = t.PinSetUrl;
            if (t.IsNavLocked) data.NavLocked.Add(data.Urls.Count);
            data.Urls.Add(url);
            data.Titles.Add(t.Title);
            SaveGroupInfo(data, t);
        }
        // 選んでいるタブより右に保存するタブが無いときは、その左隣のタブにする
        if (selectedSkipped && lastSaved >= 0) data.Selected = lastSaved;
    }
}
