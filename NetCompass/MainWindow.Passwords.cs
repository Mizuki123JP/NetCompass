using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── 独自のパスワード保存（Edge 標準の「保存しますか？」の代わり） ─────────

    /// <summary>登録済みの WebView2 → そのタブだけの秘密の文字列（PasswordScript の nonce）</summary>
    private static readonly ConditionalWeakTable<CoreWebView2, object> PwHooked = new();
    private static string? PwNonceOf(CoreWebView2 core) => PwHooked.TryGetValue(core, out var o) ? o as string : null;
    private static readonly bool PwDebug = false;   // 動作確認用：検知の途中経過をステータスバーと pwdebug.log に出す（通常は false。調べるときだけ true にする）
    private void PwDbg(string msg) { if (!PwDebug) return; StatusText.Text = "[パスワード] " + msg; PwLog(msg); }
    /// <summary>動作確認用の記録（%LocalAppData%\NetCompass\pwdebug.log）。パスワードそのものは書かない</summary>
    private static void PwLog(string msg)
    {
        if (!PwDebug) return;
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(JsonFile.Dir, "pwdebug.log"), $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}"); }
        catch (Exception) { /* 記録できなくても動作には影響しない */ }
    }
    private void PasswordManager_Click(object s, RoutedEventArgs e)
        => PasswordsWindow.OpenVerified(this);

    private int _pwSeq;       // 新しい送信が来たら、前の確認待ちをやめる
    private bool _pwBusy;     // 確認画面を出している間は、次の確認を出さない

    /// <summary>ページに検知用のスクリプトを差し込む（WebView2 ごとに1回だけ）</summary>
    private async Task HookPasswordsAsync(CoreWebView2 core)
    {
        try
        {
            if (PwHooked.TryGetValue(core, out _)) { PwLog("HookPasswords: 登録済み"); return; }
            PwLog("HookPasswords: 登録開始");
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            PwHooked.Add(core, nonce);
            // nonce 入りのスクリプトは、ページのスクリプトより先に動くこの登録だけで差し込む。
            // あとから ExecuteScriptAsync で実行すると、ページ側の仕込みで nonce を盗まれるので、してはいけない
            await core.AddScriptToExecuteOnDocumentCreatedAsync(PasswordScript.For(nonce));
            PwLog("HookPasswords: 登録完了");
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.HookPasswords", ex); PwLog("HookPasswords: エラー " + ex.Message); }
    }

    /// <summary>iframe の中のログイン欄からの通知も受ける（入れ子の iframe も、core.FrameCreated で届く）。返信はその iframe だけに送る</summary>
    private void HookPasswordFrame(BrowserTab tab, CoreWebView2 core, CoreWebView2Frame frame, object token)
    {
        try
        {
            var nonce = PwNonceOf(core);
            if (nonce == null) return;   // 本体側の登録が済んでいない WebView2 では、iframe の入力も受け付けない
            {
                EventHandler<CoreWebView2WebMessageReceivedEventArgs> onEvent = (_, e) => { if (tab.HostWindow != this || tab.WireToken != token) return; OnPasswordMessage(tab, core, e, frame); };
                frame.WebMessageReceived += onEvent;
                tab.Unwire.Add(() => frame.WebMessageReceived -= onEvent);
            }
            PwLog("iframe作成: name=" + frame.Name);
            {
                EventHandler<object> onEvent = (_, _) => { tab.PwFramesAlive.Remove(frame); tab.PwFramesPolling.Remove(frame); };
                frame.Destroyed += onEvent;
                tab.Unwire.Add(() => frame.Destroyed -= onEvent);
            }
            {
                EventHandler<CoreWebView2NavigationStartingEventArgs> onEvent = (_, a) => PwLog("iframe移動開始: " + a.Uri);
                frame.NavigationStarting += onEvent;
                tab.Unwire.Add(() => frame.NavigationStarting -= onEvent);
            }
            // スクリプトが差し込まれなかった iframe は、NetCompass 側から読み取る（nonce 入りのスクリプトは、あとから実行しない）
            {
                EventHandler<CoreWebView2DOMContentLoadedEventArgs> onEvent = (_, _) => { if (tab.PwFramesPolling.Add(frame)) _ = PwPollFrameAsync(tab, core, frame, token); };
                frame.DOMContentLoaded += onEvent;
                tab.Unwire.Add(() => frame.DOMContentLoaded -= onEvent);
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.HookPasswordFrame", ex); }
    }


    /// <summary>
    /// iframe の中のスクリプトから通知が届かない iframe（Apple のログイン欄など。ExecuteScriptAsync は動くが、postMessage が届かない）は、
    /// 一定間隔でパスワード欄の状態を読んで、「入力したパスワード欄が消えた」ときに保存の確認を出す。
    /// 欄が残ったまま空になったとき（ログイン失敗でクリアされた場合）は、保存しない。
    /// パスワード欄の無い iframe（広告・埋め込みなど）を、いつまでも短い間隔で読み続けないよう、
    ///  ・パスワード欄が見えない時間が長くなるほど、読む間隔を延ばす（0.8秒 → 2秒 → 5秒）
    ///  ・表示していないタブの iframe は、入力途中の内容を控えていないかぎり読まない
    ///  ・パスワード欄が15分間一度も見えなければ、読み取りをやめる（そのあと iframe が読み込み直されたら、また始まる）
    /// </summary>
    private async Task PwPollFrameAsync(BrowserTab tab, CoreWebView2 core, CoreWebView2Frame frame, object token)
    {
        try
        {
            await Task.Delay(2000);
            if (tab.PwFramesAlive.Contains(frame)) { PwLog("iframe: 通知が届いているため読み取りは不要"); return; }
            PwLog("iframe: 通知が届かないため、NetCompass 側から読み取ります");
            (string origin, string user, string pass)? last = null;
            var idleSince = DateTime.UtcNow;   // パスワード欄が最後に見えた（または読み取りを始めた）時刻
            while (true)
            {
                var idle = DateTime.UtcNow - idleSince;
                if (idle > TimeSpan.FromMinutes(15) && last == null) { PwLog("iframe: パスワード欄が見えないため、読み取りをやめます"); return; }
                await Task.Delay(last != null || idle < TimeSpan.FromSeconds(30) ? 800 : idle < TimeSpan.FromMinutes(2) ? 2000 : 5000);
                if (tab.HostWindow != this || tab.WireToken != token || !_tabs.Contains(tab) || tab.WebView.CoreWebView2 != core) return;
                if (IsStealth || tab.IsStealth || !App.Settings.Data.SaveAutofill || tab.ShowingPortal) { last = null; continue; }
                if (last == null && tab != _current)   // 表示していないタブの iframe は、控えている入力が無ければ読まない（見えていない間は、見えない時間に数えない）
                {
                    idleSince = DateTime.UtcNow - idle;
                    await Task.Delay(2000);
                    continue;
                }
                // 送信元は Probe の結果（ページが JSON.stringify を差し替えられる）を信用せず、location.origin を単独で読む。
                // 読み取りの前後で変わっていたら（途中でページが移ったら）使わない
                string raw, before, after;
                try
                {
                    before = await frame.ExecuteScriptAsync("location.origin");
                    raw = await frame.ExecuteScriptAsync(PasswordScript.Probe);
                    after = await frame.ExecuteScriptAsync("location.origin");
                }
                catch (Exception) { return; }   // iframe が閉じられた
                if (before != after) continue;
                string? inner = null;
                try { using var d1 = JsonDocument.Parse(raw); inner = d1.RootElement.ValueKind == JsonValueKind.String ? d1.RootElement.GetString() : null; }
                catch (Exception) { }
                if (string.IsNullOrEmpty(inner)) continue;
                using var d2 = JsonDocument.Parse(inner);
                var r = d2.RootElement;
                string? origin = PwOrigin(JsonSerializer.Deserialize<string>(before));
                if (origin == null) continue;
                if (ErrorPage.IsCertBypassed(origin, false) || ErrorPage.IsCertBypassed(core.PageUrl(), false)) { last = null; continue; }
                bool hasPw = r.TryGetProperty("p", out var pv) && pv.ValueKind == JsonValueKind.Number && pv.GetInt32() == 1;
                if (hasPw)
                {
                    idleSince = DateTime.UtcNow;
                    string w = PwStr(r, "w");
                    last = w.Length > 0 ? (origin, PwStr(r, "u"), w) : null;   // 入力があるあいだは控える。空に戻ったら失敗とみなして捨てる
                }
                else if (last is { } l)
                {
                    last = null;
                    PwLog("iframe: 入力したパスワード欄が消えたため、保存の確認へ（" + l.origin + "）");
                    _ = ConfirmPasswordSaveAsync(tab, core, l.origin, l.user, l.pass, frame);
                }
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.PwPollFrame", ex); PwLog("iframe 読み取りのエラー: " + ex.Message); }
        finally { if (tab.WireToken == token) tab.PwFramesPolling.Remove(frame); }   // 移した先で始め直した分は残す
    }

    /// <summary>「https://example.com」のような送信元。http/https 以外は null</summary>
    private static string? PwOrigin(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
        return u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    private static string PwStr(JsonElement root, string name)
        => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private void OnPasswordMessage(BrowserTab tab, CoreWebView2 core, CoreWebView2WebMessageReceivedEventArgs e, CoreWebView2Frame? frame = null)
    {
        try
        {
            PwLog("メッセージ到着: " + e.Source);
            if (IsStealth || tab.IsStealth || !App.Settings.Data.SaveAutofill) { PwDbg("受信したが、Stealth または設定オフのため無視"); return; }   // Stealth は保存も入力もしない
            if (tab.ShowingPortal || tab.WebView.CoreWebView2 != core) return;
            var origin = PwOrigin(e.Source);
            if (frame != null && origin != null) tab.PwFramesAlive.Add(frame);
            if (origin == null || (frame == null && origin != PwOrigin(core.PageUrl()))) { PwDbg($"送信元が違うため無視 ({e.Source} / {core.PageUrl()})"); return; }   // いま表示しているページ自身からのものだけ

            // 証明書エラーを無視して開いているサイトでは、入力も保存もしない（通信を乗っ取った偽ページに、本物のパスワードを渡さない）
            if (ErrorPage.IsCertBypassed(core.PageUrl(), false) || ErrorPage.IsCertBypassed(origin, false))
            { PwDbg("証明書エラーを無視中のため無視"); return; }

            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (PwStr(root, "t") == "pwDiag") { PwLog("診断: " + root.GetRawText()); return; }   // 個数と文字数だけで、中身は含まれない
            PwDbg("受信: " + PwStr(root, "t"));
            // ログイン情報の問い合わせ・選択・保存は、スクリプトだけが知っている秘密の文字列が付いたものだけ受け付ける。
            // ページの別のスクリプトが chrome.webview.postMessage を直接呼んでも、保存済みのパスワードを引き出せないようにするため
            if (PwStr(root, "t") is "pwReady" or "pwPick" or "pwSubmit")
            {
                var nonce = PwNonceOf(core);
                if (string.IsNullOrEmpty(nonce) || PwStr(root, "n") != nonce) { PwDbg("秘密の文字列が合わないため無視"); return; }
            }
            switch (PwStr(root, "t"))
            {
                case "pwReady": SendPasswordList(core, frame, origin, PwStr(root, "user"), root.TryGetProperty("pk", out var pk) && pk.ValueKind == JsonValueKind.True); break;
                case "pwPick": SendPasswordFill(core, frame, origin, PwStr(root, "user"), root.TryGetProperty("only", out var only) && only.ValueKind == JsonValueKind.True); break;
                case "pwSubmit": _ = ConfirmPasswordSaveAsync(tab, core, origin, PwStr(root, "user"), PwStr(root, "pass"), frame); break;
            }
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.OnPasswordMessage", ex); }
    }

    /// <summary>保存済みのユーザー名の一覧だけをページへ返す（パスワードは、選ばれてから渡す）。いまのユーザー名と一致するものを先頭にする</summary>
    private static void SendPasswordList(CoreWebView2 core, CoreWebView2Frame? frame, string origin, string user, bool passkey)
    {
        var users = PasswordStore.Find(origin).Select(x => x.User).ToList();
        if (users.Count == 0 && !passkey) return;   // パスキーが使えるページでは、保存が無くてもパネルを出す
        if (frame == null && PwOrigin(core.PageUrl()) != origin) return;   // 返す前にほかのサイトへ移っていたら、渡さない（iframe は、受け取る側のページが送信元 o を確かめる）
        int i = users.IndexOf(user);
        if (i > 0) { users.RemoveAt(i); users.Insert(0, user); }
        PwPost(core, frame, JsonSerializer.Serialize(new { t = "pwList", o = origin, users, theme = PwTheme() }));
    }

    /// <summary>NetCompass 本体のいまのテーマ色（選択パネルを本体の見た目に合わせるため）。ブラシが見つからなければ空にして、ページ側の標準色を使う</summary>
    private static Dictionary<string, string> PwTheme()
    {
        var d = new Dictionary<string, string>();
        void Add(string name, string key)
        {
            try { if (Application.Current.TryFindResource(key) is SolidColorBrush b) d[name] = $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}"; }
            catch (Exception ex) { Program.LogIgnored("MainWindow.PwTheme", ex); }
        }
        Add("bg", "C_FFFFFF"); Add("fg", "C_26364F"); Add("line", "C_7F8FA9");
        Add("hover", "C_DCE8F8"); Add("hoverLine", "C_A9C3E8"); Add("sub", "C_6B7A94");
        Add("band", "BandBrush"); Add("bandLine", "BandEdgeBrush"); Add("title", "C_2A5090"); Add("xHover", "C_8EA3C4");
        try { if (Application.Current.TryFindResource("MainFont") is FontFamily ff) d["font"] = ff.Source; }
        catch (Exception ex) { Program.LogIgnored("MainWindow.PwTheme.Font", ex); }
        return d;
    }

    // ───────── WebView2（Edge）側に残っている保存済みパスワードの整理 ─────────
    // IsPasswordAutosaveEnabled=false にしても、以前に Edge 側へ保存されたパスワードは入力欄で候補として出続け、NetCompass の選択パネルと重なる。
    // 消せるのは WebView2 のプロファイルごとの一括削除だけなので、確認してから1回だけ行う（「閲覧データの削除」からもいつでもできる）。
    private static bool _edgePwAsked;

    private async Task AskClearEdgePasswordsAsync(CoreWebView2 core)
    {
        try
        {
            if (_edgePwAsked || App.Settings.Data.EdgePasswordsAsked) return;
            _edgePwAsked = true;
            for (int i = 0; i < 20 && !IsVisible; i++) await Task.Delay(500);   // ウィンドウが表示されてから聞く
            if (!IsVisible) { _edgePwAsked = false; return; }
            await Task.Delay(800);
            bool yes = RetroMessage.Show(this,
                "WebView2（Edge標準）側に保存されたパスワードが残っていると、入力欄でNetCompassの「保存済みのログイン情報」と重なって表示されます。\n\n"
              + "WebView2側に保存されたパスワードを削除しますか？\n\n"
              + "・NetCompassに保存したログイン情報は消えません。\n"
              + "・WebView2側にだけ保存されていたパスワードは消えて元に戻せません。必要なものは、先にNetCompassで保存し直してください。\n"
              + "・「いいえ」を選ぶと重なったままです（あとで「閲覧データの削除」から削除できます）。",
                "パスワード候補の重なりについて", confirm: true);
            App.Settings.Data.EdgePasswordsAsked = true;
            App.Settings.Save();
            if (yes) await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.PasswordAutosave);
        }
        catch (Exception ex) { Program.LogIgnored("MainWindow.AskClearEdgePasswords", ex); }
    }

    /// <summary>iframe から来た通知には、その iframe へ返す（最上位のページには送らない）</summary>
    private static void PwPost(CoreWebView2 core, CoreWebView2Frame? frame, string json)
    {
        try { if (frame != null) frame.PostWebMessageAsJson(json); else core.PostWebMessageAsJson(json); }
        catch (Exception ex) { Program.LogIgnored("MainWindow.PwPost", ex); }   // iframe がすでに閉じられていたときなど
    }

    /// <summary>選ばれたログイン情報（ユーザー名とパスワード）をページへ渡す</summary>
    private static void SendPasswordFill(CoreWebView2 core, CoreWebView2Frame? frame, string origin, string user, bool userOnly = false)
    {
        var sel = PasswordStore.Find(origin).FirstOrDefault(x => x.User == user);
        if (sel == null) return;
        if (frame == null && PwOrigin(core.PageUrl()) != origin) return;
        PwPost(core, frame, JsonSerializer.Serialize(new { t = "pwFill", o = origin, user = sel.User, pass = userOnly ? "" : sel.Pass }));   // ユーザー名だけの欄（2段階ログインの1段目など）では、パスワードは渡さない
    }

    private async Task ConfirmPasswordSaveAsync(BrowserTab tab, CoreWebView2 core, string origin, string user, string pass, CoreWebView2Frame? frame = null)
    {
        int my = _pwSeq;
        try
        {
            if (pass.Length == 0 || pass.Length > 512 || user.Length > 256) return;
            if (PasswordStore.IsNever(origin)) { PwDbg("「保存しない」のサイトのため終了"); return; }

            var list = PasswordStore.Find(origin);
            if (user.Length == 0 && list.Count == 1) user = list[0].User;   // ユーザー名欄のないパスワード変更ページ
            var cur = list.FirstOrDefault(x => x.User == user);
            if (cur != null && cur.Pass == pass) { PwDbg("保存済みと同じため確認なし"); return; }   // 変わっていなければ、何も聞かない

            // 保存の確認を出す対象になった送信だけが、前の確認待ちを取りやめる。
            // 以前は関数の先頭で数えていたため、パスワードの無い送信（検索欄など）や保存済みと同じ送信が、待っている確認を消していた
            my = ++_pwSeq;

            // ログインに成功したように見えるまで待つ：読み込みが終わり、パスワード欄が消え、ログイン・認証のページ（AuthFlow）でもなくなったとき。
            // （Google などは、送信後にパスワード欄を消して「確認中」を出し、そのあと「確認できませんでした」のページに移るので、
            //   欄が消えただけでは成功とみなさない。ログインのページに留まったままなら、失敗とみなして保存しない）
            bool done = false;
            await Task.Delay(700);
            for (int i = 0; i < 45 && !done; i++)
            {
                if (my != _pwSeq || !_tabs.Contains(tab) || tab.WebView.CoreWebView2 != core) return;
                if (frame != null)
                {
                    // iframe 内のログイン（Apple など）：その iframe のパスワード欄が消えた（または iframe ごと閉じた）ら成功とみなす。
                    // 最上位のページが appleid.apple.com のようなログイン用のサイトのままでも、確認を出せるようにする
                    bool noPw;
                    try { noPw = await frame.ExecuteScriptAsync(PasswordScript.HasVisiblePassword) == "false"; }
                    catch (Exception) { noPw = true; }
                    if (!tab.IsLoading && noPw) done = true; else await Task.Delay(1000);
                }
                else if (!tab.IsLoading && !AuthFlow.IsAuthUrl(core.PageUrl())
                    && await core.ExecuteScriptAsync(PasswordScript.HasVisiblePassword) == "false") done = true;
                else await Task.Delay(1000);
            }
            if (!done || my != _pwSeq) { PwDbg(done ? "ほかの送信が優先されたため確認なし" : "ログイン・認証のページに留まったままか、読み込みが終わらないため、失敗とみなして確認なし"); return; }
            // ほかの確認画面が出ているときは、捨てずに閉じるまで待つ（新しい送信が来たら、そちらを優先してやめる）
            for (int w = 0; _pwBusy && w < 120; w++)
            {
                await Task.Delay(500);
                if (my != _pwSeq || !_tabs.Contains(tab) || tab.WebView.CoreWebView2 != core) return;
            }
            if (_pwBusy) return;
            PwDbg("確認画面を表示");

            _pwBusy = true;
            try
            {
                var dlg = new PasswordSaveWindow(origin, user, pass, cur != null);
                // 表示前・非表示のウィンドウを Owner にすると例外になるので、表示されているときだけ指定する
                if (IsLoaded && IsVisible) dlg.Owner = this;
                else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                dlg.ShowDialog();
                if (dlg.Choice == PasswordSaveChoice.Save)
                    StatusText.Text = PasswordStore.Upsert(origin, dlg.UserName, dlg.Password) ? "パスワードを保存しました" : "パスワードを保存できませんでした";
                else if (dlg.Choice == PasswordSaveChoice.Never)
                    PasswordStore.AddNever(origin);
            }
            finally { _pwBusy = false; }
        }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.ConfirmPasswordSave", ex); PwDbg("エラー: " + ex.Message);
            try { StatusText.Text = "パスワードの保存確認を表示できませんでした"; } catch (Exception) { }   // 黙って捨てず、知らせる
        }
    }
}
