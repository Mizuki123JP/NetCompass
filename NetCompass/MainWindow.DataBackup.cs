using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

// 設定・データの一括エクスポート／インポート（ツール > 設定・データのバックアップ）。仕組みは DataBackup.cs
public partial class MainWindow
{
    private void DataBackupMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, DataBackupMenu)) return;
        // Stealth ウィンドウでは、ふだんの設定・データを書き出したり置き換えたりしない
        foreach (var item in DataBackupMenu.Items.OfType<MenuItem>()) item.IsEnabled = !IsStealth;
    }

    /// <summary>ディスク上のファイルを読んで書き出すので、その前に、溜まっている保存を済ませる（短時間で終わる）</summary>
    private static void FlushForBackup()
    {
        ExitFlush.End();   // 終了時の期限が残っていても無視して、書き終わるまで待つ（古いファイルを書き出さない）
        try { App.Settings.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { App.Favorites.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { App.ReadingList.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { TabSetStore.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { UserScripts.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { HighlightStore.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { MemoStore.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { WatchStore.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { WatchHistoryStore.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { WatchNotifyLog.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { HideStore.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
        try { SiteStore.Flush(); } catch (Exception ex) { Program.LogIgnored("MainWindow.DataBackup.FlushForBackup", ex); }
    }

    private void DataExport_Click(object s, RoutedEventArgs e) => _ = DataExportAsync();

    private async Task DataExportAsync()
    {
        if (IsStealth) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "設定・データのエクスポート",
            Filter = "NetCompass バックアップ (*.zip)|*.zip",
            FileName = $"NetCompass-backup-{DateTime.Now:yyyyMMdd}.zip",
        };
        if (dlg.ShowDialog(this) != true) return;

        FlushForBackup();
        StatusText.Text = "設定・データを書き出しています...";
        BackupExportResult result;
        try { result = await Task.Run(() => DataBackup.Export(dlg.FileName)); }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.DataBackup.DataExportAsync", ex);
            StatusText.Text = "設定・データを書き出せませんでした";
            RetroMessage.Show(this, "書き出せませんでした。\n" + ex.Message, "設定・データのエクスポート");
            return;
        }
        if (_windowClosed) return;

        if (result.Files == 0 && result.Scripts == 0)
        {
            StatusText.Text = "書き出すデータがありませんでした";
            RetroMessage.Show(this, "書き出せるデータがありませんでした。"
                + (result.Skipped.Count > 0 ? "\n\n壊れているため入れなかったもの:\n" + string.Join("\n", result.Skipped.Select(n => "・" + n)) : ""),
                "設定・データのエクスポート");
            return;
        }
        StatusText.Text = $"設定・データを書き出しました（データ {result.Files} 個、ユーザースクリプト {result.Scripts} 個）";
        if (result.Skipped.Count > 0)
            RetroMessage.Show(this, "書き出しました。ただし、次のものは壊れている・大きすぎるなどのため入れませんでした。\n\n"
                + string.Join("\n", result.Skipped.Select(n => "・" + n)), "設定・データのエクスポート");
    }

    private void DataImport_Click(object s, RoutedEventArgs e)
    {
        if (IsStealth) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "設定・データのインポート",
            Filter = "NetCompass バックアップ (*.zip)|*.zip|すべてのファイル (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;

        var preview = DataBackup.ReadZip(dlg.FileName, out var error);
        if (preview == null) { RetroMessage.Show(this, error, "設定・データのインポート"); return; }

        var win = new DataImportWindow(preview) { Owner = this };
        if (win.ShowDialog() != true) return;
        var keys = win.SelectedKeys;
        if (keys.Count == 0) return;

        try { DataBackup.Stage(preview, keys); }
        catch (Exception ex)
        {
            Program.LogIgnored("MainWindow.DataBackup.DataImport_Click", ex);
            RetroMessage.Show(this, "復元の準備ができませんでした。いまのデータはそのままです。\n" + ex.Message, "設定・データのインポート");
            return;
        }

        if (!win.RestartNow || !App.ConfirmAbortDownloads())
        {
            StatusText.Text = "次に NetCompass を起動したときに、選んだデータを復元します";
            return;
        }

        SessionBackup.SnapshotNow();   // 再起動で、開いているタブがいったん閉じるので、いまのタブをバックアップに残す
        if (!App.RestartApp())
        {
            StatusText.Text = "再起動できませんでした。NetCompass を終了して、もう一度起動すると復元されます";
            RetroMessage.Show(this, "NetCompass を自動で再起動できませんでした。\n"
                + "NetCompass を終了して、もう一度起動すると、選んだデータが復元されます。", "設定・データのインポート");
        }
    }
}
