using System.Windows;

namespace NetCompass;

// クイックコマンド（MainWindow.CommandPalette.cs）に足す、メニューバーに無いコマンド
//   ・開いているタブの検索と切り替え（タブのタイトル・URL・サイト名・グループ名で探せる）
//   ・休止中のタブの一括再開
//   ・タブセットの保存と復元
//   ・環境設定の項目へのジャンプ
//   ・ウォッチの確認と、現在のページのウォッチ登録
public partial class MainWindow
{
    private void AddExtraPaletteCommands(List<PaletteCommand> acc)
    {
        AddTabSwitchCommands(acc);
        AddWakeAllCommand(acc);
        AddDuplicateTabCommand(acc);
        AddTabSetCommands(acc);
        AddSettingsJumpCommands(acc);
        AddWatchCommands(acc);
    }

    // ───────── 開いているタブの検索・切り替え ─────────

    private void AddTabSwitchCommands(List<PaletteCommand> acc)
    {
        var path = new[] { "タブを切り替え" };
        foreach (var t in _tabs.ToList())
        {
            var tab = t;
            var url = TabUrl(tab) ?? "";
            var title = string.IsNullOrWhiteSpace(tab.Title) ? UrlHelper.ToDisplay(url) : tab.Title.Trim();
            string host = Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : "";
            var state = string.Join("  ", new[]
            {
                tab == _current ? "現在のタブ" : "",
                tab.IsSleeping ? "休止中" : "",
                tab.IsPinned ? "ピン留め" : "",
                host,
            }.Where(x => x.Length > 0));
            var extra = $"{url} {tab.Group?.Name} tab switch go to";
            // タブのタイトル・URL は個人の情報なので、最近使ったコマンドには記録しない（remember: false）。何も入力していないときは出さない
            acc.Add(NewPaletteCommand(path, title, "", state, false, () => SwitchToTab(tab), extra, searchOnly: true));
        }
    }

    private void SwitchToTab(BrowserTab tab)
    {
        if (!_tabs.Contains(tab)) { StatusText.Text = "そのタブはすでに閉じられています"; return; }
        Select(tab);   // 折りたたまれたグループは展開され、休止中のタブは再開される
    }

    // ───────── 休止中のタブの一括再開 ─────────

    private void AddWakeAllCommand(List<PaletteCommand> acc)
    {
        int n = _tabs.Count(t => t.IsSleeping);
        if (n == 0) return;
        acc.Add(NewPaletteCommand(new[] { "タブ" }, "休止中のタブをすべて再開", "", $"{n} 個", true,
            () => _ = WakeAllSleepingAsync(), "resume wake unsleep restore all sleeping tabs"));
    }

    /// <summary>休止中のタブを、すべて再開する（多いときは、確認する。1つずつ順番に再開して、メモリや CPU が一度に増えすぎないようにする）</summary>
    private async Task WakeAllSleepingAsync()
    {
        try
        {
            var targets = _tabs.Where(t => t.IsSleeping).ToList();
            if (targets.Count == 0) { StatusText.Text = "休止中のタブはありません"; return; }
            if (targets.Count >= 10 &&
                !RetroMessage.Show(this, $"休止中の {targets.Count} 個のタブを、すべて再開します。メモリを多く使うので、時間がかかったり、動作が重くなったりすることがあります。\n\n再開しますか？", "タブの再開", true))
                return;

            int done = 0;
            foreach (var t in targets)
            {
                if (_windowClosed) return;
                if (!_tabs.Contains(t) || !t.IsSleeping) continue;
                t.LastActive = DateTime.UtcNow;   // 再開した直後に、使っていないタブとして、また休止されないようにする
                await WakeAsync(t);
                if (!t.IsSleeping) done++;
                StatusText.Text = $"休止中のタブを再開しています... ({done}/{targets.Count})";
            }
            StatusText.Text = $"休止中のタブを {done} 個再開しました";
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.PaletteExtras.WakeAllSleepingAsync", ex);
            StatusText.Text = "休止中のタブを再開できませんでした";
        }
    }

    // ───────── タブセットの保存・復元 ─────────

    private void AddTabSetCommands(List<PaletteCommand> acc)
    {
        if (IsStealth) return;   // Stealth ウィンドウでは、タブセットを使えない
        var path = new[] { "タブセット" };
        const string kw = "tab set session workspace save restore load open";

        acc.Add(NewPaletteCommand(path, "現在のタブ構成をタブセットとして保存...", "", "", true, () => TabSetSaveAs(""), kw));
        if (_activeTabSet != null && TabSetStore.Find(_activeTabSet) is { } active)
        {
            var name = active.Name;
            acc.Add(NewPaletteCommand(path, $"タブセット「{name}」に上書き保存", "", "", false,
                () => { if (TabSetStore.Find(name) is { } s) TabSetOverwrite(s); }, kw));
        }

        foreach (var set in TabSetStore.Sets.ToList())
        {
            var name = set.Name;
            var count = $"{set.Items.Count} 個";
            // タブセットの名前は個人の情報なので、最近使ったコマンドには記録しない。何も入力していないときは出さない（名前で探す）
            acc.Add(NewPaletteCommand(path, $"タブセットを開く: {name}", "", count + "  入れ替え", false,
                () => { if (TabSetStore.Find(name) is { } s) _ = OpenTabSetAsync(s, true); }, kw + " 復元", searchOnly: true));
            acc.Add(NewPaletteCommand(path, $"タブセットを現在のタブに追加して開く: {name}", "", count, false,
                () => { if (TabSetStore.Find(name) is { } s) _ = OpenTabSetAsync(s, false); }, kw + " 復元", searchOnly: true));
        }
    }

    // ───────── 環境設定の項目へジャンプ ─────────

    private void AddSettingsJumpCommands(List<PaletteCommand> acc)
    {
        foreach (var it in SettingsWindow.JumpItems())
        {
            var ordinal = it.Ordinal;
            var path = it.Section.Length > 0 ? new[] { "環境設定", it.Section } : new[] { "環境設定" };
            acc.Add(NewPaletteCommand(path, it.Label, "", "", true, () => OpenSettings(ordinal), "settings preferences options jump", searchOnly: true));
        }
    }

    // ───────── ウォッチ ─────────

    private void AddWatchCommands(List<PaletteCommand> acc)
    {
        if (IsStealth) return;
        var path = new[] { "ウォッチ" };
        acc.Add(NewPaletteCommand(path, "ウォッチを今すぐ確認", "", "", true,
            CheckWatchesNow, "watch monitor check refresh now"));
        acc.Add(NewPaletteCommand(path, "このページをウォッチ", "", "", true,
            () => StartWatchPage(_current), "watch monitor track add current page"));
    }

    private void CheckWatchesNow()
    {
        var ids = WatchStore.All().Where(w => w.Enabled).Select(w => w.Id).ToList();
        if (ids.Count == 0)
        {
            StatusText.Text = "確認できるウォッチがありません（未登録、またはすべて一時停止中です）";
            return;
        }
        int skipped = WatchService.CheckNow(ids);
        int queued = ids.Count - skipped;
        StatusText.Text = queued > 0
            ? $"ウォッチ {queued} 件の確認を始めました" + (skipped > 0 ? $"（MiniView で確認中の {skipped} 件は除外）" : "")
            : $"対象の {skipped} 件は MiniView で確認中のため、ここでは確認しません";
    }
}
