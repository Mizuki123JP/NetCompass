using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using System.IO;

namespace NetCompass;

/// <summary>
/// 一覧の1行。パスワードは、利用者がクリックして表示しているあいだだけ持つ（普段は伏せ字で、平文を一覧のデータに残さない）
/// </summary>
internal sealed class PwRow : System.ComponentModel.INotifyPropertyChanged
{
    public PwRow(string origin, string user, string updated) { Origin = origin; User = user; Updated = updated; }
    public string Origin { get; }
    public string User { get; }
    public string Updated { get; }

    private string? _pass;   // 表示中だけ入る
    public bool IsShown => _pass != null;
    public string PassDisplay => _pass == null ? "••••••••　クリックで表示" : (_pass.Length == 0 ? "（空）" : _pass);

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public void Show(string pass) { _pass = pass; Notify(); }
    public void Hide() { if (_pass == null) return; _pass = null; Notify(); }

    private void Notify()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsShown)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PassDisplay)));
    }
}

/// <summary>パスワードマネージャー：保存したパスワードの一覧と、追加・編集・コピー・削除。一覧のパスワードは伏せ字で、クリックしたときだけ表示する</summary>
public partial class PasswordsWindow : Window
{
    private List<PasswordEntry> _all = new();
    private List<PwRow> _rows = new();
    private const int ClipboardSeconds = 30;   // コピーしたパスワードは、この秒数あとにクリップボードから消す
    private const int AutoHideSeconds = 30;    // 表示したパスワードは、最後に表示してからこの秒数あとに伏せ字へ戻す
    private readonly DispatcherTimer _hideTimer = new() { Interval = TimeSpan.FromSeconds(AutoHideSeconds) };
    private bool _authInProgress;                            // Windows Hello の本人確認を出している間は、無操作でも閉じない
    private readonly DispatcherTimer _idleTimer = new();   // 操作がないまま設定した時間がたったら、このウィンドウを閉じる
    private static bool _opening;              // 本人確認の画面を出している間は、もう一度開かない

    /// <summary>
    /// パスワードマネージャーを開く入り口。先に Windows Hello（PIN・指紋・顔）で本人確認をして、成功したときだけ開く。
    /// メイン画面・環境設定のどちらからも、ここを通る
    /// </summary>
    public static void OpenVerified(Window owner) => AsyncHandler.Run(async () =>
    {
        if (_opening) return;
        _opening = true;
        try
        {
            if (!await PasswordAuth.VerifyAsync(owner)) return;
            SubWindow.Open(new PasswordsWindow { Owner = owner.IsLoaded ? owner : null });
        }
        catch (Exception ex) { Program.LogIgnored("PasswordsWindow.OpenVerified", ex); }
        finally { _opening = false; }
    }, "PasswordsWindow.OpenVerified");

    public PasswordsWindow()
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); HideAll(); };
        Closed += (_, _) => { _hideTimer.Stop(); HideAll(); };
        SetupIdleClose();
        PwList.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Delete) { Delete_Click(s, e); e.Handled = true; }
        };
        // Ctrl+F：検索欄へ
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
        PwList.SizeChanged += (_, _) => FitPassColumn();
        Loaded += (_, _) => FitPassColumn();
        Reload();
        SearchBox.Focus();
    }

    /// <summary>
    /// 操作がないまま、環境設定で選んだ時間（0 は閉じない）がたったら、自動で閉じる。
    /// キー・マウスの操作のたびに数え直す。編集画面などを開いている間（このウィンドウが操作できない間）は閉じずに、数え直す
    /// </summary>
    private void SetupIdleClose()
    {
        int minutes = App.Settings.Data.PasswordIdleCloseMinutes;
        if (minutes <= 0) return;
        _idleTimer.Interval = TimeSpan.FromMinutes(minutes);
        _idleTimer.Tick += (_, _) =>
        {
            _idleTimer.Stop();
            if (!IsEnabled || _authInProgress) { _idleTimer.Start(); return; }   // 子のウィンドウ・メッセージが開いている間は、閉じない
            Close();
        };
        void Reset() { _idleTimer.Stop(); _idleTimer.Start(); }
        // このウィンドウに向けた操作だけを数える（ほかのアプリの操作では、数え直さない）
        PreProcessInputEventHandler onInput = (_, e) =>
        {
            if (e.StagingItem.Input is MouseEventArgs or KeyEventArgs && IsActive) Reset();
        };
        InputManager.Current.PreProcessInput += onInput;
        Closed += (_, _) => { _idleTimer.Stop(); InputManager.Current.PreProcessInput -= onInput; };   // アプリ全体の入力の通知は、閉じたら必ず外す
        _idleTimer.Start();
    }

    /// <summary>パスワードの編集・CSV書き出しの前に、もう一度 Windows Hello で本人確認をする（開いたまま席を離れても、持ち出されないように）</summary>
    private async Task<bool> ConfirmSensitiveActionAsync()
    {
        _authInProgress = true;
        try { return await PasswordAuth.VerifyAsync(this); }
        finally { _authInProgress = false; _idleTimer.Stop(); _idleTimer.Start(); }   // 確認が終わったら、無操作の数え直し
    }

    /// <summary>パスワード欄の幅を、ウィンドウの残り全部に合わせる（長いパスワードも折り返して、右端で見切れないように）</summary>
    private void FitPassColumn()
    {
        if (PwList.View is not System.Windows.Controls.GridView gv) return;
        double used = 0;
        foreach (var c in gv.Columns) if (!ReferenceEquals(c, PassCol)) used += c.ActualWidth;
        double avail = PwList.ActualWidth - used - SystemParameters.VerticalScrollBarWidth - 10;
        PassCol.Width = Math.Max(240, avail);
    }

    private void HideAll() { foreach (var r in _rows) r.Hide(); }

    /// <summary>パスワード欄のクリック：伏せ字 ⇔ 表示。表示したぶんだけ、保管庫から読む</summary>
    private void PwCell_MouseDown(object s, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1) return;   // ダブルクリック（編集を開く）では切り替えない
        if ((s as FrameworkElement)?.DataContext is not PwRow row) return;
        if (row.IsShown) { row.Hide(); return; }
        row.Show(PasswordStore.GetPass(row.Origin, row.User) ?? "");
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void Reload()
    {
        // パスワード自体は一覧用のデータに持ち込まない
        _all = PasswordStore.All().Select(x => new PasswordEntry { Origin = x.Origin, User = x.User, Updated = x.Updated }).ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (PwList == null || SearchBox == null) return;
        var q = SearchBox.Text.Trim();
        var terms = q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var rows = _all
            // 空白区切りの語が、すべてサイトかユーザー名のどちらかに含まれるもの（AND 検索）
            .Where(x => terms.All(t => x.Origin.Contains(t, StringComparison.OrdinalIgnoreCase)
                                    || x.User.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .Select(x => new PwRow(x.Origin, x.User, x.Updated.ToLocalTime().ToString("yyyy/MM/dd HH:mm")))
            .ToList();
        _rows = rows;   // 作り直すので、表示中だったパスワードは伏せ字に戻る
        PwList.ItemsSource = rows;
        int never = PasswordStore.NeverList().Count;
        InfoText.Text = $"{rows.Count} 件" + (q.Length > 0 ? $"（全 {_all.Count} 件のうち）" : "")
            + "　パスワードはこのWindowsユーザーだけが読める形（DPAPI）で暗号化して保存しています。「パスワード」欄をクリックすると表示します（もう一度クリックか、" + AutoHideSeconds + " 秒で隠します）。"
            + (never > 0 ? $"「このサイトでは保存しない」にしたサイト: {never} 件" : "");
    }

    private void Search_TextChanged(object s, System.Windows.Controls.TextChangedEventArgs e) => ApplyFilter();

    private PwRow? Selected => PwList.SelectedItem as PwRow;


    private void Menu_Opened(object s, RoutedEventArgs e)
    {
        bool one = PwList.SelectedItems.Count == 1;
        MenuUser.IsEnabled = one && !string.IsNullOrEmpty(Selected?.User);
        MenuPass.IsEnabled = MenuOpen.IsEnabled = MenuEdit.IsEnabled = one;
        MenuDelete.IsEnabled = PwList.SelectedItems.Count > 0;
    }

    private void CopyUser_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { User.Length: > 0 } row) return;
        try
        {
            Clipboard.SetText(row.User);
            InfoText.Text = "ユーザー名をコピーしました";
        }
        catch (Exception ex)
        {
            Program.LogIgnored("PasswordsWindow.CopyUser", ex);
            RetroMessage.Show(this, "クリップボードにコピーできませんでした。", "パスワードマネージャー");
        }
    }

    /// <summary>サイトを新しいタブで開いて、この画面は閉じる</summary>
    private void OpenSite_Click(object s, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        // 環境設定から開いた場合もあるので、親をたどってメイン画面を探す
        var w = SubWindow.OwnerOf(this);
        while (w != null && w is not MainWindow) w = w.Owner;
        var main = w as MainWindow ?? Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        if (main == null) return;
        var url = row.Origin;
        Close();
        main.OpenInNewTab(url);
    }

    private void ImportCsv_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "パスワードCSVの取り込み", Filter = "CSVファイル (*.csv)|*.csv|すべてのファイル (*.*)|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var csv = ReadCsvText(dlg.FileName);
            var result = PasswordStore.ImportCsv(csv);
            Reload();
            RetroMessage.Show(this, $"{result.Imported} 件を取り込みました。\n{result.Skipped} 件は形式不正などの理由でスキップしました。\n同じサイト・ユーザー名の項目は上書きされています。", "CSV取り込み");
        }
        catch (Exception ex) { RetroMessage.Show(this, "取り込めませんでした。\n" + ex.Message, "CSV取り込み"); }
    }

    /// <summary>
    /// CSV を読む。UTF-8（BOM あり・なし）として正しく読めればそれを使い、読めなければ
    /// 日本語版 Excel が保存する Shift_JIS（CP932）として読む（文字化けしたまま取り込まないため）
    /// </summary>
    private static string ReadCsvText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            var text = new System.Text.UTF8Encoding(false, true).GetString(bytes);
            return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        }
        catch (System.Text.DecoderFallbackException)
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            return System.Text.Encoding.GetEncoding(932).GetString(bytes);
        }
    }

    private void ExportCsv_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        if (!await ConfirmSensitiveActionAsync()) return;
        if (!RetroMessage.Show(this, "CSVにはパスワードが平文（暗号化されていない状態）で保存されます。\nファイルを安全な場所に保存し、取り込み後は不要なCSVを削除してください。\nまた、このCSVは Excel などの表計算ソフトで開かないでください（「=」などで始まるパスワードが、数式として扱われることがあります）。\n\n書き出しますか？", "パスワードの書き出し - セキュリティ警告", confirm: true)) return;
        var dlg = new SaveFileDialog { Title = "パスワードCSVの書き出し", Filter = "CSVファイル (*.csv)|*.csv", FileName = "NetCompass_Passwords.csv", DefaultExt = ".csv" };
        if (dlg.ShowDialog(this) != true) return;
        var path = dlg.FileName;
        // 保存先の確認：平文のファイルが、同期・共有される場所や持ち運べるドライブに残らないよう、書き出す前に場所を見てもらう
        var where = PasswordCsvCleanup.RiskyLocation(path);
        if (!RetroMessage.Show(this, "次の場所に、パスワードを平文で書き出します。\n\n" + path
                + (where != null ? "\n\n⚠ この場所は" + where + "です。ほかのパソコンやクラウドにコピーされたり、ほかの人が開けたりするおそれがあります。" : "")
                + "\n\nこの場所でよろしいですか？",
                "パスワードの書き出し - 保存先の確認", confirm: true)) return;
        try { JsonFile.WriteAtomic(path, PasswordStore.ExportCsv(), new System.Text.UTF8Encoding(true)); }   // 一時ファイル経由（失敗しても、同じ名前の既存ファイルを壊さない）
        catch (Exception ex) { RetroMessage.Show(this, "書き出せませんでした。\n" + ex.Message, "CSV書き出し"); return; }
        // 書き出し後の自動削除（取り込みが済んだら不要になるファイルを、残したままにしないため）
        if (RetroMessage.Show(this, "CSVを書き出しました。パスワードは平文です。取り扱いに注意してください。\n\n保存先: " + path
                + $"\n\nこのCSVを {PasswordCsvCleanup.DeleteAfterMinutes} 分後に自動で削除しますか？\n（それより前に NetCompass を終了したときは、終了時に削除します。ほかのブラウザーなどへの取り込みは、それまでに済ませてください）\n\n「いいえ」を選ぶと、ファイルはそのまま残ります。不要になったら削除してください。",
                "CSV書き出し", confirm: true, defaultNo: true))
            PasswordCsvCleanup.Schedule(path);
    }, "PasswordsWindow.ExportCsv_Click");

    private void Add_Click(object s, RoutedEventArgs e)
    {
        var dlg = new PasswordEditWindow("", "", "", true) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (!PasswordStore.Upsert(dlg.Origin, dlg.UserName, dlg.Password))
            RetroMessage.Show(this, "保存できませんでした。", "パスワードマネージャー");
        Reload();
    }

    private void Edit_Click(object s, RoutedEventArgs e) => AsyncHandler.Run(async () =>
    {
        var row = Selected;
        if (row == null) return;
        if (!await ConfirmSensitiveActionAsync()) return;
        var pass = PasswordStore.GetPass(row.Origin, row.User) ?? "";
        var dlg = new PasswordEditWindow(row.Origin, row.User, pass, false) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (!PasswordStore.Update(row.Origin, row.User, dlg.Origin, dlg.UserName, dlg.Password))
            RetroMessage.Show(this, "保存できませんでした。", "パスワードマネージャー");
        Reload();
    }, "PasswordsWindow.Edit_Click");

    private void List_DoubleClick(object s, MouseButtonEventArgs e)
    {
        // 項目の上でのダブルクリックだけ（見出しやすき間では開かない）
        if (e.OriginalSource is DependencyObject d && System.Windows.Controls.ItemsControl.ContainerFromElement(PwList, d) != null)
            Edit_Click(s, e);
    }

    private void Copy_Click(object s, RoutedEventArgs e)
    {
        var row = Selected;
        if (row == null) return;
        var pass = PasswordStore.GetPass(row.Origin, row.User);
        if (string.IsNullOrEmpty(pass)) return;
        try
        {
            // Windows のクリップボード履歴（Win+V）・他のPCとの同期に、パスワードが残らないようにする。
            // 30秒後の Clear() では、履歴に入ったものは消せないため、最初から入れない（値は 4 バイトの 0）
            var data = new DataObject();
            data.SetText(pass);
            foreach (var fmt in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                data.SetData(fmt, new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, true);
        }
        catch (Exception ex)
        {
            Program.LogIgnored("PasswordsWindow.Copy", ex);
            RetroMessage.Show(this, "クリップボードにコピーできませんでした。", "パスワードマネージャー");
            return;
        }
        InfoText.Text = $"パスワードをコピーしました（{ClipboardSeconds} 秒後にクリップボードから消します。NetCompass を終了しても消します）";
        ClipboardWiper.Start(pass, ClipboardSeconds);   // 終了後も数えて消す別プロセス

        // このウィンドウが閉じても消せるように、アプリ全体のディスパッチャーで時間を待つ。まだ同じ内容が入っているときだけ消す
        var timer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher) { Interval = TimeSpan.FromSeconds(ClipboardSeconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try { if (Clipboard.ContainsText() && Clipboard.GetText() == pass) Clipboard.Clear(); }
            catch (Exception ex) { Program.LogIgnored("PasswordsWindow.ClearClipboard", ex); }
        };
        timer.Start();
    }

    private void Delete_Click(object s, RoutedEventArgs e)
    {
        var sel = PwList.SelectedItems.OfType<PwRow>().ToList();
        if (sel.Count == 0) return;
        if (!RetroMessage.Show(this, $"選んだ {sel.Count} 件を削除しますか？（元に戻せません）", "パスワードマネージャー", confirm: true)) return;
        foreach (var x in sel) PasswordStore.Remove(x.Origin, x.User);
        Reload();
    }

    private void ClearNever_Click(object s, RoutedEventArgs e)
    {
        var list = PasswordStore.NeverList();
        if (list.Count == 0)
        {
            RetroMessage.Show(this, "「このサイトでは保存しない」にしたサイトはありません。", "パスワードマネージャー");
            return;
        }
        if (!RetroMessage.Show(this, $"「このサイトでは保存しない」にした {list.Count} 件のサイトを、また保存を確認するように戻しますか？", "パスワードマネージャー", confirm: true)) return;
        foreach (var o in list) PasswordStore.RemoveNever(o);
        ApplyFilter();
    }
}

/// <summary>
/// 書き出したパスワードCSVの自動削除。書き出した直後の状態（更新日時と大きさ）を覚えておき、
/// 決まった時間がたったとき、または NetCompass の終了時に、変わっていなければ削除する
/// （同じ名前で別のファイルに置き換わっていたら、消さない）。予定はメモリ上だけに持つ
/// </summary>
internal static class PasswordCsvCleanup
{
    public const int DeleteAfterMinutes = 10;
    private static readonly Dictionary<string, (DateTime Stamp, long Length)> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static bool _hooked;

    public static void Schedule(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return;
        Pending[fi.FullName] = (fi.LastWriteTimeUtc, fi.Length);
        if (!_hooked && Application.Current is { } app)
        {
            _hooked = true;
            app.Exit += (_, _) => DeleteAll();
            app.SessionEnding += (_, _) => DeleteAll();
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(DeleteAfterMinutes) };
        var full = fi.FullName;
        timer.Tick += (_, _) => { timer.Stop(); TryDelete(full); };
        timer.Start();
    }

    private static void DeleteAll()
    {
        foreach (var p in Pending.Keys.ToList()) TryDelete(p);
    }

    private static void TryDelete(string path)
    {
        if (!Pending.Remove(path, out var info)) return;
        try
        {
            var fi = new FileInfo(path);
            if (fi.Exists && fi.LastWriteTimeUtc == info.Stamp && fi.Length == info.Length) fi.Delete();
        }
        catch (Exception ex) { Program.LogIgnored("PasswordCsvCleanup.TryDelete", ex); }
    }

    /// <summary>平文のファイルを置くのに注意が要る場所なら、その説明を返す（問題なければ null）</summary>
    public static string? RiskyLocation(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return "ネットワーク上のフォルダー";
            foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
                if (Environment.GetEnvironmentVariable(v) is { Length: > 0 } od && full.StartsWith(od.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    return "OneDrive で同期されるフォルダー";
            var parts = full.Split(Path.DirectorySeparatorChar);
            foreach (var name in new[] { "OneDrive", "Dropbox", "Google Drive", "My Drive", "マイドライブ", "iCloudDrive", "iCloud Drive" })
                if (parts.Any(p => p.Equals(name, StringComparison.OrdinalIgnoreCase) || p.StartsWith(name + " -", StringComparison.OrdinalIgnoreCase)))
                    return "クラウドで同期されるフォルダー（" + name + "）";
            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root))
            {
                var type = new DriveInfo(root).DriveType;
                if (type == DriveType.Network) return "ネットワーク ドライブ";
                if (type == DriveType.Removable) return "USB メモリなどの取り外せるドライブ";
            }
        }
        catch (Exception ex) { Program.LogIgnored("PasswordCsvCleanup.RiskyLocation", ex); }
        return null;
    }
}
