using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 選択範囲の翻訳（Microsoft Translator / DeepL） ─────────
    // 翻訳の入口はここだけ。Stealth・認証や決済のページ・入力フォームのあるページ・入力欄の内容は、ここで止める。
    // さらに通信の直前（TranslationService）でも、Stealth とURLを確かめ直す。
    // 将来のページ全体翻訳も、この ProbeForTranslate / TranslateBlockReason を通してから始めること。

    private sealed record TranslateProbe(bool Form, bool SelBlocked, string Text, List<string> Frames, bool Translated);

    /// <summary>ページの中を調べる。失敗・時間切れは null（呼び出し側は「翻訳しない」側に倒す）</summary>
    private static async Task<TranslateProbe?> ProbeForTranslate(CoreWebView2 core, int timeoutMs)
    {
        try
        {
            var task = core.ExecuteScriptAsync(TranslateScript.Probe);
            if (await Task.WhenAny(task, Task.Delay(timeoutMs)) != task) return null;
            var json = await task;
            if (string.IsNullOrEmpty(json) || json == "null") return null;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var frames = new List<string>();
            if (root.TryGetProperty("frames", out var fr) && fr.ValueKind == JsonValueKind.Array)
                foreach (var f in fr.EnumerateArray()) if (f.ValueKind == JsonValueKind.String && f.GetString() is { } s) frames.Add(s);
            return new TranslateProbe(
                root.TryGetProperty("form", out var a) && a.ValueKind != JsonValueKind.False,       // 読み取れないときは true（安全側）
                root.TryGetProperty("selBlocked", out var b) && b.ValueKind != JsonValueKind.False,
                root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "",
                frames,
                root.TryGetProperty("translated", out var tr) && tr.ValueKind == JsonValueKind.True);
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Translate.ProbeForTranslate", ex); return null; }
    }

    /// <summary>翻訳してはいけない理由（翻訳してよいなら null）</summary>
    private static string? TranslateBlockReason(bool stealth, string? url, TranslateProbe? probe)
    {
        var reason = TranslationGuard.BlockReason(stealth, url);
        if (reason != null) return reason;
        if (probe == null) return "ページの状態を確認できなかったため、翻訳を使えません";
        if (probe.Form) return TranslationGuard.FormReason;
        foreach (var f in probe.Frames)   // ログインや決済の部品を埋め込んだページ
            if (TranslationGuard.UrlBlockReason(f) == TranslationGuard.SensitiveReason) return TranslationGuard.FormReason;
        return null;
    }

    /// <summary>選択した文字の右クリックメニューに「選択範囲を翻訳」を足す。翻訳できないページでは、押せない状態＋理由で出す</summary>
    private void AddTranslateItem(ContextMenu cm, BrowserTab tab, CoreWebView2 core, Window owner, Action finish)
    {
        bool stealth = IsStealth || tab.IsStealth;
        var url = core.PageUrl();
        if (!TranslationGuard.ShouldOfferMenu(stealth, url)) return;   // Stealth・翻訳できない種類のページでは、項目を出さない

        // メニューを出すときは、URL だけで判定する（ページの中は調べない。右クリックの待ちを無くすため）。
        // 入力欄・ログイン部品などの確認は、押して実行するとき（StartTranslateSelection）に必ずやり直す
        var block = TranslationGuard.BlockReason(stealth, url);
        var mi = new MenuItem { Header = block == null ? "選択範囲を翻訳" : "選択範囲を翻訳（このページでは無効）", IsEnabled = block == null };
        if (block != null) { mi.ToolTip = block; ToolTipService.SetShowOnDisabled(mi, true); }
        else mi.Click += (_, _) => { finish(); StartTranslateSelection(tab, core, owner); };
        cm.Items.Add(mi);
    }

    /// <summary>選択範囲を取り直して（メニューを開いたあとに変わっていてもよいように）、翻訳の画面を開く</summary>
    private void StartTranslateSelection(BrowserTab tab, CoreWebView2 core, Window owner) => AsyncHandler.Run(async () =>
    {
        try
        {
            bool stealth = IsStealth || tab.IsStealth;
            var url = core.PageUrl();
            var probe = await ProbeForTranslate(core, 1500);
            var block = TranslateBlockReason(stealth, url, probe);
            if (block != null) { StatusText.Text = block; return; }
            if (probe!.SelBlocked) { StatusText.Text = "入力欄や編集できる部分を含む範囲は、翻訳できません"; return; }
            var text = probe.Text.Trim();
            if (text.Length == 0) { StatusText.Text = "翻訳する文字を取得できませんでした（フレームの中の文字は翻訳できません）"; return; }
            bool truncated = text.Length > TranslationService.MaxSelectionChars;
            if (truncated)
            {
                int n = TranslationService.MaxSelectionChars;
                if (char.IsHighSurrogate(text[n - 1])) n--;
                text = text.Substring(0, n);
            }
            new TranslateWindow(text, stealth, url, truncated) { Owner = owner }.Show();
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Translate.StartTranslateSelection", ex); }
    }, "MainWindow.StartTranslateSelection");

    // ───────── ページ全体の翻訳 ─────────

    private CancellationTokenSource? _pageTranslateCts;   // 翻訳中の1件（同時に走らせるのは1つだけ）

    private BrowserTab? _pageTranslateTab;   // 翻訳中の1件のタブ

    /// <summary>翻訳を使ったタブで次のページを読み込み終えたら、続けて翻訳する（環境設定でオフにできる）</summary>
    private void ContinueTranslation(BrowserTab tab, CoreWebView2 core) => AsyncHandler.Run(async () =>
    {
        int seq = ++tab.TranslateSeq;
        if (!tab.TranslateContinues || !App.Settings.Data.TranslateContinue) return;
        if (_pageTranslateTab == tab) _pageTranslateCts?.Cancel();   // 前のページの翻訳はやめる
        var url = core.PageUrl();
        await Task.Delay(500);   // 読み込み直後に組み立てられる本文と、自動のリーダーモードを待つ
        for (int i = 0; _pageTranslateCts != null && i < 300; i++) await Task.Delay(200);   // ほかのタブの翻訳が終わるのを待つ
        if (seq != tab.TranslateSeq || _pageTranslateCts != null || !_tabs.Contains(tab) || tab.HostWindow != this) return;
        if (!tab.TranslateContinues || !App.Settings.Data.TranslateContinue || tab.ReaderOn || tab.ShowingPortal || tab.IsSleeping) return;
        if (tab.WebView.CoreWebView2 != core || core.PageUrl() != url) return;
        StartTranslatePage(tab, core, auto: true);
    }, "MainWindow.ContinueTranslation");

    /// <summary>右クリックメニューに「ページ全体を翻訳」（翻訳済みなら「翻訳を元に戻す」）を足す</summary>
    private void AddTranslatePageItem(ContextMenu cm, BrowserTab tab, CoreWebView2 core, Action finish)
    {
        bool stealth = IsStealth || tab.IsStealth;
        var url = core.PageUrl();
        if (!TranslationGuard.ShouldOfferMenu(stealth, url)) return;

        if (tab.PageTranslated)   // 翻訳済みかは、ページに問い合わせず、タブ側の印で持つ。元に戻すだけなら何も送らないので、いつでも出す
        {
            var back = new MenuItem { Header = "翻訳を元に戻す" };
            back.Click += (_, _) => { finish(); tab.PageTranslated = false; tab.TranslateContinues = false; RestorePageTranslation(core); };
            cm.Items.Add(back);
            return;
        }
        var block = TranslationGuard.BlockReason(stealth, url);   // 入力欄などの確認は、実行するとき（StartTranslatePage）にやり直す
        var mi = new MenuItem { Header = block == null ? "ページ全体を翻訳" : "ページ全体を翻訳（このページでは無効）", IsEnabled = block == null };
        if (block != null) { mi.ToolTip = block; ToolTipService.SetShowOnDisabled(mi, true); }
        else mi.Click += (_, _) => { finish(); StartTranslatePage(tab, core); };
        cm.Items.Add(mi);
    }

    private void RestorePageTranslation(CoreWebView2 core) => AsyncHandler.Run(async () =>
    {
        try
        {
            await core.ExecuteScriptAsync(TranslatePageScript.Restore);
            StatusText.Text = "翻訳を元に戻しました";
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Translate.RestorePageTranslation", ex); }
    }, "MainWindow.RestorePageTranslation");

    /// <summary>ページ全体を翻訳する。安全確認 → 本文の文だけ取り出す → C#側で翻訳 → 文字だけ書き戻す</summary>
    private void StartTranslatePage(BrowserTab tab, CoreWebView2 core, bool auto = false) => AsyncHandler.Run(async () =>
    {
        if (_pageTranslateCts != null) { StatusText.Text = "ページを翻訳している最中です"; return; }
        var cts = _pageTranslateCts = new CancellationTokenSource();
        _pageTranslateTab = tab;
        bool reloaded = false;   // 翻訳中の再読み込み・移動（同じ URL でも別の文書になる）
        EventHandler<CoreWebView2ContentLoadingEventArgs> onLoading = (_, _) => reloaded = true;
        core.ContentLoading += onLoading;
        try
        {
            bool stealth = IsStealth || tab.IsStealth;
            var url = core.PageUrl();

            var probe = await ProbeForTranslate(core, 1500);
            var block = TranslateBlockReason(stealth, url, probe);
            if (block != null) { StatusText.Text = block; return; }
            if (!auto) tab.TranslateContinues = true;

            StatusText.Text = "ページを翻訳しています...";
            var json = await core.ExecuteScriptAsync(TranslatePageScript.Collect);
            var items = new List<KeyValuePair<int, string>>();
            bool truncated = false;
            using (var doc = JsonDocument.Parse(string.IsNullOrEmpty(json) ? "null" : json))
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) { StatusText.Text = "このページの文章を取り出せませんでした"; return; }
                if (root.TryGetProperty("already", out var al) && al.ValueKind == JsonValueKind.True) { tab.PageTranslated = true; StatusText.Text = "このページはすでに翻訳しています"; return; }
                truncated = root.TryGetProperty("truncated", out var tr) && tr.ValueKind == JsonValueKind.True;
                if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var it in arr.EnumerateArray())
                        if (it.ValueKind == JsonValueKind.Array && it.GetArrayLength() == 2
                            && it[0].TryGetInt32(out var idx) && it[1].ValueKind == JsonValueKind.String && it[1].GetString() is { Length: > 0 } text)
                            items.Add(new(idx, text));
            }
            if (items.Count == 0) { StatusText.Text = "翻訳する文章が見つかりませんでした"; await core.ExecuteScriptAsync(TranslatePageScript.Restore); return; }

            (string[] Texts, string? DetectedLanguage) res;
            try { res = await TranslationService.TranslateManyAsync(items.Select(x => x.Value).ToList(), stealth, url, cts.Token); }
            catch { await SafeRestore(core); throw; }   // 失敗したら、取り出しのための控えを片付ける

            // 書き戻す直前の確認：別のページに移った・タブを閉じた・翻訳できない状態になった、のいずれでも書き戻さない
            if (reloaded || !_tabs.Contains(tab) || core.PageUrl() != url) { await SafeRestore(core); return; }
            var again = TranslateBlockReason(stealth, url, await ProbeForTranslate(core, 1500));
            if (again != null) { await SafeRestore(core); StatusText.Text = again; return; }

            if (res.DetectedLanguage != null && string.Equals(res.DetectedLanguage, App.Settings.Data.TranslateTarget, StringComparison.OrdinalIgnoreCase))
            {
                await SafeRestore(core);
                StatusText.Text = "このページはすでに" + TranslationLanguages.NameOf(res.DetectedLanguage) + "のようです";
                return;
            }
            var pairs = items.Select((x, i) => new KeyValuePair<int, string>(x.Key, res.Texts[i]));
            await core.ExecuteScriptAsync(TranslatePageScript.Apply(pairs));
            if (reloaded) return;
            tab.PageTranslated = true;
            StatusText.Text = "ページを翻訳しました（" + TranslationLanguages.NameOf(App.Settings.Data.TranslateTarget) + "）"
                + (res.DetectedLanguage != null ? " ・原文の言語: " + TranslationLanguages.NameOf(res.DetectedLanguage) : "")
                + (truncated ? " ・長いため、先頭の部分だけ翻訳しました" : "")
                + "。元に戻すには右クリック →「翻訳を元に戻す」";
        }
        catch (OperationCanceledException) { }
        catch (TranslateException ex)
        {
            StatusText.Text = "翻訳できませんでした: " + ex.Message;
            bool setup = ex.Kind is TranslateError.NotConfigured or TranslateError.Unauthorized or TranslateError.Forbidden;
            if (setup) tab.TranslateContinues = false;
            if (setup && !auto
                && RetroMessage.Show(this, ex.Message + "\n\n環境設定を開きますか？", "翻訳", confirm: true))
                Settings_Click(this, new RoutedEventArgs());
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.Translate.StartTranslatePage", ex);   // 翻訳した文章は記録しない
            StatusText.Text = "ページの翻訳中に問題が起きました";
        }
        finally
        {
            try { core.ContentLoading -= onLoading; }
            catch (Exception ex) { Program.LogIgnored("MainWindow.Translate.Unhook", ex); }   // タブを閉じた後は外せない
            _pageTranslateCts = null;
            _pageTranslateTab = null;
            cts.Dispose();
        }
    }, "MainWindow.StartTranslatePage");

    private static async Task SafeRestore(CoreWebView2 core)
    {
        try { await core.ExecuteScriptAsync(TranslatePageScript.Restore); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.Translate.SafeRestore", ex); }
    }

    /// <summary>翻訳の画面から環境設定を開く（設定を変えたあとの反映は、ふだんの設定画面と同じ）</summary>
    internal static void OpenSettingsForTranslate() => ReturnTarget(false).Settings_Click(null!, new RoutedEventArgs());
}
