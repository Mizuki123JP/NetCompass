using System.Diagnostics;
using System.IO.Compression;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace NetCompass;

/// <summary>公式サイトのZIP（または exe そのもの）を検証し、実行ファイルだけを入れ替える</summary>
public static class Updater
{
    private const long MaxZipBytes = 300L * 1024 * 1024;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly string RootDir = Path.Combine(JsonFile.Dir, "update");
    private static string StagingDir => Path.Combine(RootDir, "staging");
    private static string ZipPath => Path.Combine(RootDir, "download.zip");
    private static string ExePath => Path.Combine(RootDir, "download.exe");
    /// <summary>ダウンロードするのが exe そのものか（ファイル名が .exe）。そうでなければ ZIP として扱う</summary>
    private static bool IsExeDownload(UpdateInfo info) => info.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    private static string DownloadPath(UpdateInfo info) => IsExeDownload(info) ? ExePath : ZipPath;
    private static string PendingPath => Path.Combine(RootDir, "pending-update.json");
    private static bool _busy;

    /// <summary>更新ウィザードが開いていれば、前に出して true を返す</summary>
    public static bool ShowActiveWizard()
    {
        var wizard = Application.Current.Windows.OfType<UpdateWizardWindow>().FirstOrDefault();
        if (wizard == null) return false;
        if (wizard.Owner is { WindowState: WindowState.Minimized } owner) owner.WindowState = WindowState.Normal;
        if (wizard.WindowState == WindowState.Minimized) wizard.WindowState = WindowState.Normal;
        wizard.Activate();
        return true;
    }

    /// <summary>
    /// 更新のZIP（または exe）の署名を確かめるための公開鍵（ECDSA P-256 の SubjectPublicKeyInfo を Base64 にしたもの）。
    /// 公式サイトが乗っ取られても偽の更新を入れられないよう、ダウンロードするファイルに添えた署名（同じ場所の「ファイル名.sig」）を、この鍵で確かめる。
    /// 空のあいだは、署名を確かめない。値が入っているので、署名の無い更新・署名が合わない更新はすべて拒否する。
    /// 鍵の作り方と署名のしかたは、tools/SignRelease.cs を参照
    /// </summary>
    private static readonly string UpdatePublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEtfg9Ky+DRpcVjhwQcepzw2pfXlZaYYKJo1p5KdiQ+vZGGU9q30WVTMHr2cLoQY7lmnLLnKwgJ5lesaZtEnUcvw==";

    private static Window? FindOwner()
    {
        var app = Application.Current;
        return app?.Windows.OfType<MainWindow>().FirstOrDefault(w => w.IsActive)
               ?? app?.Windows.OfType<MainWindow>().FirstOrDefault();
    }

    private static bool CanWriteTo(string directory)
    {
        try
        {
            var test = Path.Combine(directory, ".nc-write-test-" + Guid.NewGuid().ToString("N"));
            using (File.Create(test)) { }
            File.Delete(test);
            return true;
        }
        catch (Exception ex) { Program.LogIgnored("Updater.CanWriteTo", ex); return false; }
    }

    internal static async Task DownloadAndApplyAsync(UpdateInfo info)
    {
        if (ShowActiveWizard()) return;
        if (_busy) { RetroMessage.Show(FindOwner(), "更新の処理中です。", "更新"); return; }
        _busy = true;
        UpdateWizardWindow? wizard = null;
        var exe = Environment.ProcessPath;
        var targetDir = string.IsNullOrEmpty(exe) ? null : Path.GetDirectoryName(exe);
        try
        {
            if (targetDir == null || !CanWriteTo(targetDir))
            {
                if (RetroMessage.Show(FindOwner(), "NetCompass のあるフォルダーに書き込めないため、自動では更新できません。\n公式サイトを開きますか？", "更新", true)) UpdateNotifier.OpenPage();
                return;
            }
            if (!IsOfficialHttps(info.Url)) throw new InvalidDataException("公式サイト以外のダウンロードURLは使用できません。");
            // 無駄なダウンロードをしないよう、ダウンロードの前に確かめられることは先に確かめる
            if (info.Version <= ParseVersion(AboutWindow.AppVersion)) throw new InvalidDataException("現在のバージョンより新しい更新ではありません。");
            ClearStaleBackup(exe!, exe + ".old");
            Directory.CreateDirectory(RootDir);
            DeleteDir(StagingDir);
            Directory.CreateDirectory(StagingDir);
            try { if (File.Exists(ZipPath)) File.Delete(ZipPath); } catch { }
            TryDelete(ExePath);
            var downloadPath = DownloadPath(info);

            wizard = new UpdateWizardWindow(FindOwner(), info);
            wizard.Show();
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(wizard.Token))
            {
            cts.CancelAfter(TimeSpan.FromMinutes(15));
            using (var response = await Http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri is not { } finalUri || !UpdateNotifier.SameOfficialSite(finalUri))
                    throw new InvalidDataException("公式サイト以外へ転送されたため、更新ファイルを使用できません。");
                var length = response.Content.Headers.ContentLength;
                if (length > MaxZipBytes) throw new InvalidDataException("更新ファイルが大きすぎます。");
                using var source = await response.Content.ReadAsStreamAsync(cts.Token);
                using var destination = new FileStream(downloadPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long total = 0;
                int previous = -2;
                while (true)
                {
                    var count = await source.ReadAsync(buffer.AsMemory(), cts.Token);
                    if (count == 0) break;
                    total += count;
                    if (total > MaxZipBytes) throw new InvalidDataException("更新ファイルが大きすぎます。");
                    await destination.WriteAsync(buffer.AsMemory(0, count), cts.Token);
                    var percent = length is > 0 ? (int)(total * 100 / length.Value) : -1;
                    if (percent != previous) { previous = percent; wizard.ShowProgress(percent); }
                }
                await destination.FlushAsync(cts.Token);
            }
            }

            wizard.ShowVerifying();
            await VerifySignatureAsync(info, downloadPath);
            wizard.Token.ThrowIfCancellationRequested();
            string newExe;
            if (IsExeDownload(info)) newExe = downloadPath;   // exe そのものを取得したときは、展開せずにそのまま使う
            else
            {
                using var archive = ZipFile.OpenRead(ZipPath);
                if (archive.Entries.Count == 0) throw new InvalidDataException("ZIPファイルに内容がありません。");
                ZipFile.ExtractToDirectory(ZipPath, StagingDir, overwriteFiles: false);
                newExe = FindExe(StagingDir, Path.GetFileName(exe!))
                    ?? throw new InvalidDataException("ZIPの中に NetCompass.exe が見つかりませんでした。");
            }
            VerifyExecutable(newExe, info);
            if (info.Version <= ParseVersion(AboutWindow.AppVersion)) throw new InvalidDataException("現在のバージョンより新しい更新ではありません。");

            var oldExe = exe + ".old";
            if (File.Exists(oldExe)) throw new IOException("前回のバックアップファイル NetCompass.exe.old が残っています。安全のため更新を中止しました。");
            var replacementExe = exe + ".new";
            TryDelete(replacementExe);

            // 勝手に閉じないよう、終了してよいかを確かめる。ダウンロード中の項目も確かめる（取りやめたときは、何も変えない）
            // ダウンロード中の項目を残したいときは、ウィザードに戻って後でやり直せる
            for (bool ask = true; ; ask = false)
            {
                if (!await wizard.WaitForInstallAsync(ask))
                {
                    DeleteDir(StagingDir);
                    TryDelete(ZipPath);
                    TryDelete(ExePath);
                    wizard.Close();
                    return;
                }
                if (App.ConfirmAbortDownloads()) break;
            }


            wizard.ShowInstalling();
            var pending = new PendingUpdate(Path.GetFullPath(exe!), Path.GetFullPath(oldExe), "pending");
            WritePending(pending);
            try
            {
                // AppData とアプリの保存先が別ドライブでも入れ替えられるよう、先に同じフォルダーへコピーする
                File.Copy(newExe, replacementExe, overwrite: false);
                // 実行中ファイルを .old へ退避し、新版に置き換える操作を同一ボリューム上で原子的に行う
                File.Replace(replacementExe, exe!, oldExe, ignoreMetadataErrors: true);
            }
            catch
            {
                TryDelete(replacementExe);
                TryRestore(exe!, oldExe);
                TryDelete(PendingPath);
                throw;
            }

            if (!App.RestartApp())
            {
                TryDelete(exe!);
                TryRestore(exe!, oldExe);
                TryDelete(PendingPath);
                throw new IOException("NetCompass を再起動できませんでした。");
            }
        }
        catch (Exception ex)
        {
            bool cancelled = ex is OperationCanceledException && wizard?.Token.IsCancellationRequested == true;
            if (!cancelled) Program.LogIgnored("Updater.DownloadAndApply", ex);
            wizard?.Close();
            DeleteDir(StagingDir);
            TryDelete(ZipPath);
            TryDelete(ExePath);
            if (cancelled) return;   // ウィザードで中止した
            var message = ex is OperationCanceledException ? "ダウンロードに時間がかかりすぎました。" : ex.Message;
            if (RetroMessage.Show(FindOwner(), "更新できませんでした。\n" + message + "\n\n公式サイトを開きますか？", "更新", true)) UpdateNotifier.OpenPage();
        }
        finally { _busy = false; }
    }

    /// <summary>ダウンロードしたファイル（ZIP または exe）の署名（ファイル名.sig。Base64の ECDSA P-256 / SHA-256）を、UpdatePublicKey で確かめる。鍵が空なら何もしない</summary>
    private static async Task VerifySignatureAsync(UpdateInfo info, string filePath)
    {
        if (UpdatePublicKey.Length == 0) return;

        var builder = new UriBuilder(info.Url);
        builder.Path += ".sig";
        var sigUri = builder.Uri;
        if (!UpdateNotifier.SameOfficialSite(sigUri)) throw new InvalidDataException("公式サイト以外の署名ファイルは使用できません。");

        const int MaxSigBytes = 4096;
        byte[] signature;
        using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1)))
        using (var response = await Http.GetAsync(sigUri, HttpCompletionOption.ResponseHeadersRead, cts.Token))
        {
            if ((int)response.StatusCode == 404) throw new InvalidDataException("更新ファイルの署名（.sig）が公式サイトに見つかりませんでした。安全のため更新を中止しました。");
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is not { } finalUri || !UpdateNotifier.SameOfficialSite(finalUri))
                throw new InvalidDataException("公式サイト以外へ転送されたため、署名ファイルを使用できません。");
            if (response.Content.Headers.ContentLength > MaxSigBytes) throw new InvalidDataException("署名ファイルが大きすぎます。");
            var raw = await response.Content.ReadAsByteArrayAsync(cts.Token);
            if (raw.Length > MaxSigBytes) throw new InvalidDataException("署名ファイルが大きすぎます。");
            try { signature = Convert.FromBase64String(Encoding.ASCII.GetString(raw).Trim()); }
            catch (FormatException) { throw new InvalidDataException("署名ファイルの形式が正しくありません。"); }
        }

        bool valid;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdatePublicKey), out _);
            using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            valid = ecdsa.VerifyData(file, signature, HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            Program.LogIgnored("Updater.VerifySignature", ex);
            valid = false;
        }
        if (!valid) throw new InvalidDataException("更新ファイルの署名が一致しません。改ざんされている可能性があるため、更新を中止しました。");
    }

    private static bool IsOfficialHttps(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && UpdateNotifier.SameOfficialSite(uri);
    }

    private static Version ParseVersion(string text)
    {
        if (!Version.TryParse(text.Trim().TrimStart('v', 'V'), out var v)) return new Version(0, 0, 0, 0);
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    private static void VerifyExecutable(string path, UpdateInfo info)
    {
        var versionInfo = FileVersionInfo.GetVersionInfo(path);
        if (!string.Equals(versionInfo.ProductName?.Trim(), "NetCompass", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新のexeの製品名が NetCompass ではありません。");
        if (!Version.TryParse(versionInfo.FileVersion, out var fileVersion))
            throw new InvalidDataException("更新のexeのファイルバージョンを確認できませんでした。");
        var actual = new Version(fileVersion.Major, fileVersion.Minor, Math.Max(fileVersion.Build, 0), Math.Max(fileVersion.Revision, 0));
        if (actual != info.Version) throw new InvalidDataException($"ファイル名のバージョン {info.VersionText} とexeのファイルバージョン {actual} が一致しません。");
    }

    private static string? FindExe(string directory, string name)
        => Directory.EnumerateFiles(directory, name, SearchOption.AllDirectories)
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).FirstOrDefault();

    private sealed class PendingUpdate
    {
        public string TargetExe { get; set; } = "";
        public string OldExe { get; set; } = "";
        public string State { get; set; } = "";
        /// <summary>State を "started" にしたプロセス（新版の初回起動）。古い pending-update.json には無い（0）</summary>
        public int Pid { get; set; }
        public long PidStartTicks { get; set; }
        public PendingUpdate() { }
        public PendingUpdate(string targetExe, string oldExe, string state)
            => (TargetExe, OldExe, State) = (targetExe, oldExe, state);
    }

    /// <summary>
    /// 前回の更新の退避ファイル（NetCompass.exe.old）が残っているとき、更新を続けてよいように整える。
    /// 更新の記録（pending-update.json）がこの実行ファイルの入れ替え中・起動確認中を示しているなら、旧版へ戻すのに使うので消さずに中止する。
    /// 記録が無い・読めない・別の場所の実行ファイルのものなら、ただの古い残りなので消す（残したままだと、以後ずっと更新できなくなる）
    /// </summary>
    private static void ClearStaleBackup(string exe, string oldExe)
    {
        if (!File.Exists(oldExe)) return;
        PendingUpdate? p = null;
        try { if (File.Exists(PendingPath)) p = JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllText(PendingPath)); }
        catch (Exception ex) { Program.LogIgnored("Updater.ClearStaleBackup", ex); }   // 読めない記録では旧版へ戻せないので、古い残りとして扱う
        if (p != null && SamePath(p.TargetExe, exe) && SamePath(p.OldExe, oldExe))
            throw new IOException("前回の更新がまだ確定していないため、更新を中止しました。NetCompass を一度終了して、起動し直してください。");
        TryDelete(oldExe);
        if (File.Exists(oldExe))
            throw new IOException("前回の更新で残ったバックアップ（NetCompass.exe.old）を削除できませんでした。手動で削除してから、もう一度お試しください。");
    }

    private static bool SamePath(string a, string b)
    {
        try { return Path.GetFullPath(a).Equals(Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) { Program.LogIgnored("Updater.SamePath", ex); return false; }
    }

    private static void WritePending(PendingUpdate pending)
    {
        Directory.CreateDirectory(RootDir);
        JsonFile.WriteAtomic(PendingPath, JsonSerializer.Serialize(pending));   // 途中で落ちても壊れた状態で残さない
    }

    /// <summary>起動時に前回の更新結果を判定する。falseなら旧版の起動を手配して終了する</summary>
    internal static bool PrepareStartup()
    {
        try
        {
            if (!File.Exists(PendingPath)) return true;
            var p = JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllText(PendingPath));
            if (p == null || !Path.GetFullPath(Environment.ProcessPath ?? "").Equals(Path.GetFullPath(p.TargetExe), StringComparison.OrdinalIgnoreCase)) return true;
            if (p.State == "pending")
            {
                WritePending(new PendingUpdate(p.TargetExe, p.OldExe, "started") { Pid = Environment.ProcessId, PidStartTicks = SelfStartTicks() });
                return true;
            }
            // 新版の初回起動がまだ立ち上がっている最中に、もう1つ起動された（既定のブラウザーとしてリンクを開いた・アイコンを2回押した等）だけなら、
            // 前回の起動に失敗したわけではない。ここで旧版へ戻すと、動き始めている新版ごと更新を取り消してしまう
            if (StartedByOtherLiveProcess(p)) return true;
            RestoreAndRestart(p);
            return false;
        }
        catch (Exception ex) { Program.LogIgnored("Updater.PrepareStartup", ex); return true; }
    }

    private static long SelfStartTicks()
    {
        try { return Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks; }
        catch (Exception ex) { Program.LogIgnored("Updater.SelfStartTicks", ex); return 0; }
    }

    /// <summary>
    /// State を "started" にしたのが、自分ではない別のプロセスで、しかもそれがまだ動いているか。
    /// 動いているなら、新版は起動の途中（または起動済み）なので、失敗とはみなさない。
    /// 記録が無い（古い形式）・そのプロセスが終わっている・番号が別のプロセスに使い回されている・調べられないときは false（従来どおり、失敗として扱う。
    /// 調べられないときに true にすると、起動できない新版がいつまでも戻らなくなるため）
    /// </summary>
    private static bool StartedByOtherLiveProcess(PendingUpdate p)
    {
        if (p.Pid <= 0 || p.Pid == Environment.ProcessId) return false;
        try
        {
            using var other = Process.GetProcessById(p.Pid);
            if (other.HasExited) return false;
            return p.PidStartTicks == 0 || other.StartTime.ToUniversalTime().Ticks == p.PidStartTicks;
        }
        catch (ArgumentException) { return false; }   // そのプロセスはもう無い
        catch (Exception ex) { Program.LogIgnored("Updater.StartedByOtherLiveProcess", ex); return false; }
    }

    internal static void MarkStartupSucceeded()
    {
        try
        {
            var runningExe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(runningExe)) TryDelete(runningExe + ".failed");
            if (!File.Exists(PendingPath)) return;
            var p = JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllText(PendingPath));
            if (p == null || !Path.GetFullPath(Environment.ProcessPath ?? "").Equals(Path.GetFullPath(p.TargetExe), StringComparison.OrdinalIgnoreCase)) return;
            TryDelete(p.OldExe);
            TryDelete(PendingPath);
            DeleteDir(StagingDir);
            TryDelete(ZipPath);
            TryDelete(ExePath);
        }
        catch (Exception ex) { Program.LogIgnored("Updater.MarkStartupSucceeded", ex); }
    }

    internal static void RecoverAfterStartupFailure()
    {
        try
        {
            if (!File.Exists(PendingPath)) return;
            var p = JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllText(PendingPath));
            if (p?.State == "started" && File.Exists(p.OldExe) && !StartedByOtherLiveProcess(p)) RestoreAndRestart(p);
        }
        catch (Exception ex) { Program.LogIgnored("Updater.RecoverAfterStartupFailure", ex); }
    }

    private static void RestoreAndRestart(PendingUpdate pending)
    {
        var failed = pending.TargetExe + ".failed";
        try
        {
            if (File.Exists(pending.TargetExe) && File.Exists(pending.OldExe))
                File.Replace(pending.OldExe, pending.TargetExe, failed, ignoreMetadataErrors: true);
            else if (File.Exists(pending.OldExe))
                File.Move(pending.OldExe, pending.TargetExe, overwrite: true);
            TryDelete(PendingPath);
            var psi = new ProcessStartInfo(pending.TargetExe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(pending.TargetExe) ?? "" };
            psi.ArgumentList.Add("--wait-pid=" + Environment.ProcessId);
            Process.Start(psi);
        }
        catch (Exception ex) { Program.LogIgnored("Updater.RestoreAndRestart", ex); }
    }

    private static void TryRestore(string target, string old)
    {
        try
        {
            if (!File.Exists(old)) return;
            if (File.Exists(target)) File.Replace(old, target, target + ".failed", ignoreMetadataErrors: true);
            else File.Move(old, target);
        }
        catch (Exception ex) { Program.LogIgnored("Updater.TryRestore", ex); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Program.LogIgnored("Updater.TryDelete", ex); }
    }

    private static void DeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) { Program.LogIgnored("Updater.DeleteDir", ex); }
    }
}
