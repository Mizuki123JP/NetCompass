using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace NetCompass;

// クイックコマンド（いわゆるコマンドパレット）。Ctrl+Shift+P／ツール > クイックコマンド
// メニューバーの機能を名前で検索して実行する。
//
// 一覧は、メニューバー（MainMenu）を実行時にたどって作る。メニューに項目を足したり名前を変えたりすれば、
// ここは何も直さなくても自動で追従する。項目の実行は、メニューを押したときと同じ Click ハンドラをそのまま呼ぶ。
//   ・テーマ／ユーザーエージェント／最近閉じたタブ／お気に入り／あとで読む／タブセットのように、開いたときに中身を作るメニューは、
//     SubmenuOpened を起こして最新にしてから集める（なので、お気に入りやタブセットの名前でも検索できる）
//   ・使えない（無効の）項目は出さない
//   ・チェック付きの項目（広告ブロックなど）は、右側に現在の状態（✓ オン／オフ）を出す
// メニューバーに無い「現在のタブの操作」（複製・ピン留め・MiniView で表示など、タブの右クリックにあるもの）も「タブ」として加える
public partial class MainWindow
{
    private sealed class PaletteCommand
    {
        /// <summary>最近使ったコマンドの記録用。お気に入りなど、中身が変わる（個人の情報を含む）ものは空（記録しない）</summary>
        public string Id { get; init; } = "";
        /// <summary>メニューの道筋（例: 「ファイル」「ツール › タブセット」）</summary>
        public string PathText { get; init; } = "";
        /// <summary>一覧に出す道筋（薄い色で、項目名の前に「ツール › ウォッチ ›」のように出す）</summary>
        /// <summary>項目名を、検索した言葉に当たった部分で区切ったもの（絞り込みのたびに作り直す。検索していないときは null）</summary>
        public IReadOnlyList<PaletteTitleRun>? TitleRuns { get; set; }
        public string PathDisplay => PathText.Length > 0 ? PathText + " ›" : "";
        public string Title { get; init; } = "";
        public string Shortcut { get; init; } = "";
        /// <summary>もとのショートカット キー（ショートカット キーのカスタマイズで変える前のもの）</summary>
        public string DefaultShortcut { get; init; } = "";
        public string State { get; init; } = "";
        public Action Run { get; init; } = () => { };
        /// <summary>何も入力していないときは一覧に出さない（開いているタブ・設定項目のように、数が多くて、探すために使うもの）。最近使ったものは、空欄でも出る</summary>
        public bool SearchOnly { get; init; }
        public int Order { get; set; }
        public int RecentRank { get; set; } = -1;
        /// <summary>これまでに実行した回数（個人の情報を含むため記録しないものは 0）</summary>
        public int UseCount { get; set; }
        public bool ShowRecent { get; set; }

        // 検索用（正規化済み）
        public string NTitle { get; set; } = "";
        public string NPath { get; set; } = "";
        public string NExtra { get; set; } = "";
        public string NFull { get; set; } = "";

        public string RightText => string.Join("   ", new[] { State, Shortcut, ShowRecent ? "よく使う" : "" }.Where(x => x.Length > 0));
    }

    private List<PaletteCommand> _paletteAll = new();

    // ───────── 開く／閉じる ─────────

    private void QuickCommand_Click(object s, RoutedEventArgs e)
        // メニューが閉じてフォーカスが戻ったあとに開く（先に開くと、メニューにフォーカスを取り返される）
        => Dispatcher.BeginInvoke(new Action(ToggleCommandPalette), DispatcherPriority.Background);

    private void ToggleCommandPalette()
    {
        if (CommandPalettePopup.IsOpen) { CommandPalettePopup.IsOpen = false; return; }
        if (TabSearchPopup.IsOpen) TabSearchPopup.IsOpen = false;

        _paletteAll = BuildPaletteCommands();

        // Web 表示領域の上端の中央に出す
        double host = ContentHost.ActualWidth > 0 ? ContentHost.ActualWidth : ActualWidth;
        double w = Math.Clamp(host - 40, 320, 640);
        CommandPaletteFrame.Width = w;
        CommandPalettePopup.HorizontalOffset = Math.Max(0, (host - w) / 2);
        CommandPalettePopup.VerticalOffset = 8;

        CommandPaletteBox.Text = "";
        RefreshCommandPalette();
        CommandPalettePopup.IsOpen = true;
    }

    private void CommandPalettePopup_Opened(object? s, EventArgs e) =>
        Dispatcher.BeginInvoke(() => { CommandPaletteBox.Focus(); Keyboard.Focus(CommandPaletteBox); }, DispatcherPriority.Input);

    /// <summary>ページ（WebView2）をクリックしたなど、入力欄からフォーカスが外れたら閉じる（WebView2 上のクリックは Popup が検知できないため）</summary>
    private void CommandPaletteBox_LostKeyboardFocus(object s, KeyboardFocusChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (CommandPalettePopup.IsOpen && !CommandPaletteFrame.IsKeyboardFocusWithin) CommandPalettePopup.IsOpen = false;
        }, DispatcherPriority.Background);

    private void CommandPaletteBox_TextChanged(object s, TextChangedEventArgs e) => RefreshCommandPalette();

    // ───────── 入力（キー・マウス） ─────────

    private void CommandPaletteBox_PreviewKeyDown(object s, KeyEventArgs e)
    {
        // IME の変換中は、↑↓・Enter・Esc が ImeProcessed で届く。それは変換のためのキーなので触らない
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        int n = CommandPaletteList.Items.Count;
        switch (e.Key)
        {
            case Key.Down:
            case Key.Up:
            case Key.PageDown:
            case Key.PageUp:
                if (n > 0)
                {
                    int step = e.Key is Key.PageDown or Key.PageUp ? 8 : 1;
                    int dir = e.Key is Key.Down or Key.PageDown ? 1 : -1;
                    CommandPaletteList.SelectedIndex = Math.Clamp(CommandPaletteList.SelectedIndex + dir * step, 0, n - 1);
                    CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
                }
                e.Handled = true;
                return;
            case Key.Enter:
                RunPaletteCommand(CommandPaletteList.SelectedItem as PaletteCommand);
                e.Handled = true;
                return;
            case Key.Escape:
                CommandPalettePopup.IsOpen = false;
                try { _current?.WebView.Focus(); } catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.CommandPalette.CommandPaletteBox_PreviewKeyDown", ignoredEx1); }
                e.Handled = true;
                return;
        }
        // 開いている間にもう一度 Ctrl+Shift+P で閉じる
        if (key == Key.P && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            CommandPalettePopup.IsOpen = false;
            try { _current?.WebView.Focus(); } catch (Exception ignoredEx2) { Program.LogIgnored("MainWindow.CommandPalette.CommandPaletteBox_PreviewKeyDown", ignoredEx2); }
            e.Handled = true;
        }
    }

    private void CommandPaletteList_MouseUp(object s, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d &&
            ItemsControl.ContainerFromElement(CommandPaletteList, d) is ListBoxItem { Content: PaletteCommand c })
            RunPaletteCommand(c);
    }

    // ───────── 実行 ─────────

    private void RunPaletteCommand(PaletteCommand? c)
    {
        if (c == null) return;
        CommandPalettePopup.IsOpen = false;
        RememberPaletteCommand(c.Id);
        // ポップアップが閉じてから実行する。ページにフォーカスを戻しておくので、
        // 「ページ内を検索」「アドレスバーに移動」のようにフォーカスを動かすコマンドは、そのあとで自分のフォーカスを取れる
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { _current?.WebView.Focus(); } catch (Exception ignoredEx3) { Program.LogIgnored("MainWindow.CommandPalette.RunPaletteCommand", ignoredEx3); }
            try { c.Run(); }
            catch (Exception ex) { StatusText.Text = "コマンドを実行できませんでした: " + ex.Message; }
        }), DispatcherPriority.Input);
    }

    /// <summary>最近使ったコマンドに覚える（Stealth では残さない）</summary>
    private void RememberPaletteCommand(string id)
    {
        if (id.Length == 0 || IsStealth) return;
        var list = App.Settings.Data.RecentCommands;
        list.Remove(id);
        list.Insert(0, id);
        if (list.Count > SettingsData.QuickCommandRecentMax)
            list.RemoveRange(SettingsData.QuickCommandRecentMax, list.Count - SettingsData.QuickCommandRecentMax);
        // 実行した回数も数える（よく使うものを上に出すため）。多くなりすぎたら、回数の少ないものから忘れる
        var counts = App.Settings.Data.CommandUseCounts;
        counts[id] = counts.TryGetValue(id, out var n) ? n + 1 : 1;
        if (counts.Count > SettingsData.QuickCommandUseMax)
            foreach (var k in counts.Where(kv => kv.Key != id).OrderBy(kv => kv.Value).Select(kv => kv.Key)
                         .Take(counts.Count - SettingsData.QuickCommandUseMax).ToList())
                counts.Remove(k);
        App.Settings.Save();
    }

    // ───────── 絞り込みと並べ替え ─────────

    private void RefreshCommandPalette()
    {
        var terms = PaletteNorm(CommandPaletteBox.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var recent = App.Settings.Data.RecentCommands;
        var counts = App.Settings.Data.CommandUseCounts;
        foreach (var c in _paletteAll)
        {
            c.RecentRank = c.Id.Length > 0 ? recent.IndexOf(c.Id) : -1;
            c.UseCount = c.Id.Length > 0 && counts.TryGetValue(c.Id, out var uc) ? uc : 0;
            c.ShowRecent = false;
        }

        List<PaletteCommand> shown;
        if (terms.Length == 0)
        {
            // 空欄: よく使うもの（実行した回数が多く、最近使ったものほど上）を先頭に最大10件、そのあとはメニューの並び順
            var top = _paletteAll.Where(c => c.UseCount > 0 || c.RecentRank >= 0)
                .OrderByDescending(PaletteUseScore).ThenBy(c => c.RecentRank < 0 ? int.MaxValue : c.RecentRank).Take(10).ToList();
            foreach (var c in top) c.ShowRecent = true;
            shown = top.Concat(_paletteAll.Where(c => !c.ShowRecent && !c.SearchOnly)).ToList();
        }
        else
        {
            shown = _paletteAll
                .Select(c => (c, score: PaletteScore(c, terms)))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score)
                .ThenByDescending(x => PaletteUseScore(x.c))   // 同点なら、よく使うもの・最近使ったものを先に
                .ThenBy(x => x.c.Order)
                .Select(x => x.c).ToList();
        }

        // 項目名の中の、検索した言葉に当たった部分を目立たせる（一覧の行を作り直すときに使う）
        foreach (var c in shown) c.TitleRuns = terms.Length == 0 ? null : PaletteTitleRuns(c.Title, terms);

        CommandPaletteList.ItemsSource = shown;
        CommandPaletteEmpty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CommandPaletteList.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        CommandPaletteList.SelectedIndex = shown.Count == 0 ? -1 : 0;
        if (CommandPaletteList.SelectedItem != null) CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
    }

    /// <summary>よく使う度合い：実行した回数に、最近使ったものほど大きな加点（直近の1件が +4）</summary>
    private static double PaletteUseScore(PaletteCommand c) =>
        c.UseCount + (c.RecentRank >= 0 ? (SettingsData.QuickCommandRecentMax - c.RecentRank) * 0.5 : 0);

    /// <summary>
    /// 項目名を、検索した言葉に「そのまま」当たった部分で区切る（全角/半角・大文字小文字・ひらがな/カタカナの違いは区別しない）。
    /// メニュー名や英語の別名・飛び飛びの一致で見つかったものは、項目名の中に当たる部分が無いので、区切らない
    /// </summary>
    private static IReadOnlyList<PaletteTitleRun> PaletteTitleRuns(string title, string[] terms)
    {
        var plain = new[] { new PaletteTitleRun(title, false) };
        if (title.Length == 0) return plain;
        try
        {
            // 1文字（サロゲートペアは2文字で1組）ずつ揃えて、揃えたあとの文字が、もとのどの位置のものかを控える
            var norm = new StringBuilder(title.Length);
            var map = new List<int>(title.Length);
            for (int i = 0; i < title.Length; i++)
            {
                int len = char.IsHighSurrogate(title[i]) && i + 1 < title.Length && char.IsLowSurrogate(title[i + 1]) ? 2 : 1;
                var piece = title.Substring(i, len);
                var n = len == 1 && char.IsSurrogate(piece[0]) ? piece : PaletteNorm(piece);   // 片方だけのサロゲートは、そのまま
                foreach (var ch in n) { norm.Append(ch); map.Add(i); }
                i += len - 1;
            }

            var ns = norm.ToString();
            var hit = new bool[title.Length];
            bool any = false;
            foreach (var term in terms)
            {
                if (term.Length == 0) continue;
                for (int idx = ns.IndexOf(term, StringComparison.Ordinal); idx >= 0; idx = ns.IndexOf(term, idx + term.Length, StringComparison.Ordinal))
                {
                    for (int k = idx; k < idx + term.Length && k < map.Count; k++) hit[map[k]] = true;
                    any = true;
                }
            }
            if (!any) return plain;

            // サロゲートペアの片方だけが当たったときは、組の両方を当たりにそろえる
            for (int i = 0; i + 1 < title.Length; i++)
                if (char.IsHighSurrogate(title[i]) && char.IsLowSurrogate(title[i + 1])) hit[i] = hit[i + 1] = hit[i] || hit[i + 1];

            var runs = new List<PaletteTitleRun>();
            int start = 0;
            for (int i = 1; i <= title.Length; i++)
            {
                if (i < title.Length && hit[i] == hit[start]) continue;
                runs.Add(new PaletteTitleRun(title.Substring(start, i - start), hit[start]));
                start = i;
            }
            return runs;
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.CommandPalette.PaletteTitleRuns", ex); return plain; }
    }

    /// <summary>すべての語（空白区切り）に合うときだけ点を返す。合わなければ 0</summary>
    private static int PaletteScore(PaletteCommand c, string[] terms)
    {
        int total = 0;
        foreach (var t in terms)
        {
            int s = PaletteTermScore(c, t);
            if (s == 0) return 0;
            total += s;
        }
        // 同じ点なら、短いタイトルを上に（「新しいタブ」を「新しいタブセット…」より先に）
        return total * 10 - Math.Min(c.NTitle.Length, 9);
    }

    private static int PaletteTermScore(PaletteCommand c, string term)
    {
        int i = c.NTitle.IndexOf(term, StringComparison.Ordinal);
        if (i == 0) return 100;
        if (i > 0) return !char.IsLetterOrDigit(c.NTitle[i - 1]) ? 80 : 70;   // 語の先頭での一致を、語の途中より上に
        if (c.NPath.Contains(term, StringComparison.Ordinal)) return 50;      // メニュー名（「ファイル」「お気に入り」など）
        if (c.NExtra.Contains(term, StringComparison.Ordinal)) return 45;     // 英語の別名・ショートカットキー
        // 飛び飛びの一致（「ファイル保存」→ ファイル › 名前を付けて保存）
        if (term.Length >= 2 && PaletteIsSubsequence(term, c.NFull)) return 15;
        return 0;
    }

    private static bool PaletteIsSubsequence(string term, string text)
    {
        int j = 0;
        foreach (var ch in text)
            if (j < term.Length && ch == term[j]) j++;
        return j == term.Length;
    }

    /// <summary>検索用に揃える: 全角/半角・大文字小文字・カタカナ/ひらがなの違いを無視する</summary>
    private static string PaletteNorm(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var n = s.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var sb = new StringBuilder(n.Length);
        foreach (var ch in n)
            sb.Append(ch is >= '\u30A1' and <= '\u30F6' ? (char)(ch - 0x60) : ch);   // カタカナ → ひらがな
        return sb.ToString();
    }

    // ───────── コマンド一覧の作成 ─────────

    /// <param name="includeSelf">クイックコマンド自身も入れる（ショートカット キーのカスタマイズ用）</param>
    private List<PaletteCommand> BuildPaletteCommands(bool includeSelf = false)
    {
        // 開いたときに中身を作るメニューは、SubmenuOpened を起こして最新にしてから集める
        foreach (var m in new[] { ThemeMenu, ClosedMenu, FavMenu, ReadLaterMenu, TabSetMenu, SessionBackupMenu, UaMenu })
        {
            try { m.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, m)); } catch (Exception ignoredEx4) { Program.LogIgnored("MainWindow.CommandPalette.BuildPaletteCommands", ignoredEx4); }
        }

        var acc = new List<PaletteCommand>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var path = new List<string>();
        foreach (var top in MainMenu.Items.OfType<MenuItem>())
            VisitPaletteMenuItem(top, path, false, acc, seen, includeSelf);

        AddTabPaletteCommands(acc);
        AddExtraPaletteCommands(acc);   // 開いているタブの切り替え・休止タブの一括再開・タブセット・設定項目（MainWindow.PaletteExtras.cs）
        for (int i = 0; i < acc.Count; i++) acc[i].Order = i;
        return acc;
    }

    private bool IsDynamicPaletteMenu(MenuItem mi) =>
        ReferenceEquals(mi, ThemeMenu) || ReferenceEquals(mi, ClosedMenu) || ReferenceEquals(mi, TabSetMenu) || ReferenceEquals(mi, SessionBackupMenu) || ReferenceEquals(mi, UaMenu);

    private void VisitPaletteMenuItem(MenuItem mi, List<string> path, bool dyn, List<PaletteCommand> acc, HashSet<string> seen, bool includeSelf = false)
    {
        if (!includeSelf && ReferenceEquals(mi, QuickCommandMenuItem)) return;                    // 自分自身は出さない
        if (mi.Visibility != Visibility.Visible) return;
        if (mi.Header is not string raw) return;
        var name = CleanMenuText(raw);
        if (name.Length == 0) return;
        bool isDyn = dyn || (mi.Tag as string) == "dyn";

        if (mi.HasItems)
        {
            // セッションのバックアップは1件ごとに3項目あり大量に並ぶので、個々のバックアップは出さない（フォルダーを開く項目だけ残す）
            if (ReferenceEquals(mi.Parent, SessionBackupMenu)) return;
            // サブメニューの親そのものは実行できない。中身を、道筋（メニュー名）を足しながら集める
            path.Add(name);
            bool childDyn = dyn || IsDynamicPaletteMenu(mi);
            foreach (var child in mi.Items.OfType<MenuItem>())
                VisitPaletteMenuItem(child, path, childDyn, acc, seen, includeSelf);
            path.RemoveAt(path.Count - 1);
            return;
        }

        if (!mi.IsEnabled) return;                                                 // 「（読み込み中）」「（なし）」など、使えない項目
        // 履歴とツールの両方にある「閲覧データの削除」のように、同じ名前の固定の項目は最初の1つだけにする
        if (!isDyn && !seen.Add(TrimDots(name))) return;

        string state = mi.IsCheckable ? (mi.IsChecked ? "✓ オン" : "オフ") : (mi.IsChecked ? "✓ 選択中" : "");
        var item = mi;
        // メニューの表示はカスタマイズ後のキーに書き換えてあるので、もとのキーは控えから取る
        var defKeys = _menuDefaultGestures.TryGetValue(item, out var dk) ? dk : item.InputGestureText ?? "";
        acc.Add(NewPaletteCommand(path, name, defKeys, state, !isDyn, () =>
        {
            if (!item.IsEnabled) return;
            if (item.IsCheckable) item.IsChecked = !item.IsChecked;                // メニューを押したときと同じ（先に状態を反転してから Click）
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        }));
    }

    private static PaletteCommand NewPaletteCommand(IReadOnlyList<string> path, string title, string shortcut, string state, bool remember, Action run,
        string extra = "", bool searchOnly = false)
    {
        var pathText = string.Join(" › ", path);
        var keywords = new StringBuilder();
        foreach (var seg in path.Append(title))
            if (PaletteAliases.TryGetValue(TrimDots(seg), out var kw)) keywords.Append(kw).Append(' ');
        keywords.Append(shortcut).Append(' ').Append(extra);

        var id = remember ? PaletteId(pathText, title) : "";
        var defaultShortcut = shortcut;
        shortcut = KeyBindingStore.Effective(id, shortcut);
        var c = new PaletteCommand
        {
            Id = id,
            DefaultShortcut = defaultShortcut,
            PathText = pathText,
            Title = title,
            Shortcut = shortcut,
            State = state,
            Run = run,
            SearchOnly = searchOnly,
        };
        c.NTitle = PaletteNorm(title);
        c.NPath = PaletteNorm(pathText);
        c.NExtra = PaletteNorm(keywords.ToString() + " " + shortcut);
        c.NFull = c.NPath + " " + c.NTitle;
        return c;
    }

    /// <summary>コマンドの識別子（最近使ったもの・ショートカット キーの割り当てに使う）</summary>
    private static string PaletteId(string pathText, string title) => (pathText.Length > 0 ? pathText + " › " : "") + title;

    /// <summary>メニューの表示名から、アクセスキーの印を取り除く。「新しいタブ(_T)」→「新しいタブ」、「__」は文字としての「_」</summary>
    private static string CleanMenuText(string header)
    {
        var h = Regex.Replace(header, @"\(_[A-Za-z0-9]\)", "");
        var sb = new StringBuilder(h.Length);
        for (int i = 0; i < h.Length; i++)
        {
            if (h[i] != '_') { sb.Append(h[i]); continue; }
            if (i + 1 < h.Length && h[i + 1] == '_') { sb.Append('_'); i++; }      // 「__」→「_」。単独の「_」はアクセスキーの印なので捨てる
        }
        return sb.ToString().Trim();
    }

    private static string TrimDots(string s) => s.TrimEnd('.', '…', ' ');

    // ───────── メニューバーに無い、現在のタブの操作 ─────────

    private void AddTabPaletteCommands(List<PaletteCommand> acc)
    {
        var path = new[] { "タブ" };
        void Add(string title, Action run, string state = "", string shortcut = "") =>
            acc.Add(NewPaletteCommand(path, title, shortcut, state, true, run));

        var tab = _current;
        if (tab != null)
        {
            Add("タブを複製", () => RunTabHandler(tab, TabDuplicate_Click));
            if (_tabs.Count > 1)
                Add("新しいウィンドウに移動", () => MoveTabToNewWindow(tab));
            if (!IsStealth)
                Add(tab.IsPinned ? "ピン留めを外す" : "タブをピン留め", () => RunTabHandler(tab, TabPin_Click));
            if (!tab.IsPinned)   // ピン留め中は、保護を解除できない
                Add("タブを保護", () => RunTabHandler(tab, TabProtect_Click), tab.IsProtected ? "✓ オン" : "オフ");
            Add("リンクを常に新しいタブで開く", () => ToggleNavLock(tab), tab.IsNavLocked ? "✓ オン" : "オフ");
            Add("タブをミュート", () => ToggleMute(tab), tab.IsMuted ? "✓ オン" : "オフ", "Ctrl+M");
            if (_tabs.Count > 1) Add("他のタブをミュート", () => MuteOtherTabs(tab));
            if (!tab.IsPinned)
            {
                Add("MiniViewで表示", () => OpenMiniView(tab));
                Add("MiniViewで再生", () => OpenMiniViewVideo(tab));
            }
            if (!tab.IsSleeping)
                Add("タブを休止", () => RunTabHandler(tab, TabSleep_Click));
            if (_tabs.Count > 1)
            {
                Add("他のタブをすべて休止", () => RunTabHandler(tab, TabSleepOthers_Click));
                Add("同じサイトのタブを選択", () => RunTabHandler(tab, TabSelectSameSite_Click));
                Add("他のタブを閉じる", () => RunTabHandler(tab, TabCloseOthers_Click));
            }
            if (_tabs.IndexOf(tab) < _tabs.Count - 1)
                Add("右側のタブをすべて閉じる", () => RunTabHandler(tab, TabCloseRight_Click));
        }
        Add("開いているタブを検索", ToggleTabSearch, "", "Ctrl+Shift+A");
        Add("アドレスバーに移動", () => { FsReveal(); AddressBox.Focus(); }, "", "Ctrl+L / F6");
        Add("検索ボックスに移動", () => { FsReveal(); FocusSearch(); }, "", "Ctrl+E");
    }

    /// <summary>タブの右クリックメニューの処理を、指定したタブに対して呼ぶ。
    /// それらの処理は「右クリックしたタブ」を、MenuItem の親の ContextMenu の PlacementTarget から取るので、同じ形の入れ物を作って渡す</summary>
    private void RunTabHandler(BrowserTab tab, Action<object, RoutedEventArgs> handler)
    {
        if (!_tabs.Contains(tab)) return;
        var holder = new FrameworkElement { DataContext = tab };
        var menu = new ContextMenu { PlacementTarget = holder };
        var item = new MenuItem();
        menu.Items.Add(item);
        handler(item, new RoutedEventArgs(MenuItem.ClickEvent, item));
    }

    // ───────── 英語などの別名（検索用。メニューの表示には出ない） ─────────
    // 表示名（アクセスキーと末尾の「...」を除いたもの）をキーに、検索で一致させたい別名を並べる。
    // ここに無い項目も、日本語の名前・メニュー名・ショートカットキーでは検索できる

    private static readonly Dictionary<string, string> PaletteAliases = new(StringComparer.Ordinal)
    {
        // メニュー名
        ["ファイル"] = "file", ["編集"] = "edit", ["表示"] = "view", ["履歴"] = "history", ["お気に入り"] = "favorites bookmarks",
        ["あとで読む"] = "read later reading list", ["ツール"] = "tools", ["ヘルプ"] = "help", ["タブ"] = "tab",
        ["テーマ"] = "theme color skin dark light", ["バーの表示"] = "show hide bars toolbar",
        ["最近閉じたタブ"] = "recently closed tabs", ["タブセット"] = "tab set session workspace",
        ["ユーザーエージェント"] = "user agent ua spoof",
        // ファイル
        ["新しいタブ"] = "new tab", ["新しいウィンドウ"] = "new window",
        ["新しい Stealth ウィンドウ"] = "stealth private incognito inprivate new window",
        ["タブを閉じる"] = "close tab", ["閉じたタブを開き直す"] = "reopen closed tab restore undo",
        ["ファイルを開く"] = "open file", ["名前を付けて保存"] = "save as html",
        ["PDFとして保存"] = "save pdf export", ["ページ全体をスクリーンショットで保存"] = "screenshot capture full page image png",
        ["印刷"] = "print", ["印刷プレビュー"] = "print preview",
        ["ページをメールで送信"] = "mail email send share", ["プロパティ"] = "properties page info", ["終了"] = "exit quit close app",
        // 編集
        ["切り取り"] = "cut", ["コピー"] = "copy", ["すべて選択"] = "select all",
        ["追跡パラメータを除いてURLをコピー"] = "copy url link address clean tracking utm parameters remove strip share",
        ["すべてのタブをコピー"] = "copy all tabs urls links list markdown share export",
        ["このページのURLをQRコードで表示"] = "qr code qrcode url share phone smartphone mobile scan",
        ["ページ内を検索"] = "find search in page", ["環境設定"] = "settings preferences options config",
        // 表示
        ["リンクバー"] = "link bar favorites bar", ["ステータスバー"] = "status bar",
        ["中止"] = "stop cancel", ["最新の情報に更新"] = "refresh reload",
        ["拡大"] = "zoom in bigger", ["縮小"] = "zoom out smaller", ["100%"] = "zoom reset default actual size",
        ["リーダーモード"] = "reader mode reading view", ["ページのソース"] = "view source html code",
        ["分割表示: 左右に並べる"] = "split view side by side vertical", ["分割表示: 上下に並べる"] = "split view stacked horizontal",
        ["分割表示を解除"] = "close exit split view", ["全画面表示"] = "fullscreen full screen",
        // 履歴・お気に入り・あとで読む
        ["戻る"] = "back previous", ["進む"] = "forward next", ["ホーム"] = "home start page",
        ["履歴を表示"] = "history show fulltext full text content search 本文 本文検索", ["閲覧データの削除"] = "clear browsing data history cookies cache delete",
        ["お気に入りに追加"] = "add favorite bookmark star", ["フォルダーを指定して追加"] = "add favorite to folder bookmark",
        ["お気に入りの整理"] = "manage organize favorites bookmarks",
        ["お気に入りのインポート"] = "import favorites bookmarks", ["お気に入りのエクスポート"] = "export favorites bookmarks",
        ["このページをあとで読む"] = "read later add reading list save",
        ["あとで読むリストを表示"] = "reading list show read later",
        // ツール
        ["開発者ツール"] = "devtools developer tools inspect console f12", ["タスクマネージャー"] = "task manager process memory cpu",
        ["ダウンロードの表示"] = "downloads show files", ["ポップアップ ブロック"] = "popup blocker block",
        ["広告ブロック"] = "ad block adblock ads advertisement",
        ["選択して要素を非表示"] = "hide element block remove pick", ["このサイトの非表示設定を解除"] = "reset unhide hidden elements",
        ["このページにメモを追加"] = "add memo note sticky", ["このページのメモをすべて削除"] = "delete clear memos notes",
        ["メモの一覧"] = "memo list notes", ["選択した文字をハイライト"] = "highlight marker selection",
        ["このページのハイライトをすべて削除"] = "clear delete highlights markers",
        ["スクラップブック"] = "scrapbook clippings notes highlights memos reading list research export markdown html",
        ["サイトごとの権限・設定"] = "site settings permissions camera microphone zoom",
        ["ウォッチ"] = "watch monitor tracking",
        ["ウォッチを今すぐ確認"] = "watch monitor check refresh now",
        ["このページをウォッチ"] = "watch monitor track add current page",
        ["ウォッチの通知履歴"] = "watch notification history log sent email webhook",
        ["ウォッチの通知先の設定"] = "watch notification destination email smtp webhook discord slack toast",
        ["設定・データのバックアップ"] = "backup restore export import settings data zip",
        // ヘルプ
        ["ショートカット キー一覧"] = "keyboard shortcuts keys hotkeys help",
        ["ショートカット キーのカスタマイズ"] = "customize keyboard shortcuts keys hotkeys keybindings remap assign change", ["バージョン情報"] = "about version",
        // タブ（メニューバーに無い操作）
        ["タブを複製"] = "duplicate clone copy tab", ["新しいウィンドウに移動"] = "move tab to new window detach tear off", ["タブをピン留め"] = "pin tab", ["ピン留めを外す"] = "unpin tab",
        ["タブを保護"] = "protect lock tab prevent close", ["タブをミュート"] = "mute unmute sound audio silent tab", ["他のタブをミュート"] = "mute other tabs all sound audio silent",
        ["MiniViewで表示"] = "miniview mini view picture in picture pip float small window",
        ["MiniViewで再生"] = "miniview mini view play video only youtube movie picture in picture pip float small window",
        ["タブを休止"] = "sleep suspend discard hibernate memory tab", ["他のタブをすべて休止"] = "sleep other tabs suspend memory",
        ["同じサイトのタブを選択"] = "select same site host domain tabs",
        ["他のタブを閉じる"] = "close other tabs", ["右側のタブをすべて閉じる"] = "close tabs to the right",
        ["開いているタブを検索"] = "tab search find switch go to tab", ["アドレスバーに移動"] = "address bar url location focus",
        ["検索ボックスに移動"] = "search box focus web search",
    };
}
