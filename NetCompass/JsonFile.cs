using System.IO;
using System.Text;

namespace NetCompass;

/// <summary>
/// 保存用の JSON ファイルを読むときの共通の部品。
/// 読み込みに失敗したとき（壊れている・形式が合わない など）は、そのファイルを消さずに「ファイル名.bad-日時」へ移す。
/// そうしないと、空の状態で起動したあとの最初の保存で、元のファイルが空の内容で上書きされてしまうため。
///  ・ファイルが他のプログラムに使われているだけ（IOException）のときは、移さない（壊れているわけではない）
///  ・退避したファイルは、1つのファイルにつき新しい3つまで残す
///  ・退避したことは crash.log に書き、起動後に1回だけ画面でも知らせる（TakeQuarantined）
/// </summary>
public static class JsonFile
{
    private const int KeepBad = 3;
    private static readonly object Gate = new();
    private static readonly List<string> _quarantined = new();

    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetCompass");

    /// <summary>
    /// ファイルを「一時ファイルに書いてから置き換える」方法で保存する。
    /// 書き込み中に終了・クラッシュ・電源断が起きても、元のファイルは壊れず、書きかけの内容を他の処理が読むこともない。
    /// 一時ファイルはディスクに書き出し終えてから置き換える。失敗したときは一時ファイルを消して、例外をそのまま投げる
    /// </summary>
    public static void WriteAtomic(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        // 一時ファイルの名前は固定なので、同じファイルへの書き込みが同時に走ると、
        // 後から来た側が失敗し、その後始末で先に書いていた側の一時ファイルまで消してしまう。
        // 保存先ごとに順番を待たせて、重ならないようにする（別のファイルへの書き込みは待たせない）
        lock (PathLocks.GetOrAdd(Path.GetFullPath(path), _ => new object()))
        {
            BackupIfUnreadable(path);   // 読み込めなかったファイルを、空の内容で上書きする前に取っておく
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);   // OS のキャッシュではなく、ディスクまで書き終える
                }
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); } catch (Exception ignoredEx0) { Program.LogIgnored("JsonFile.WriteAtomic", ignoredEx0); }
                throw;
            }
        }
    }

    /// <summary>読み込めなかった（他のプログラムが使用中など。壊れてはいない）ファイルのフルパス。Gate の中でだけ触る</summary>
    private static readonly HashSet<string> Unreadable = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 読み込めなかったファイルへの、最初の保存の直前に呼ぶ。
    /// 読めなかった側は空の内容で始めているので、そのまま書くと元のファイルが失われる。
    /// そのため「ファイル名.unread-日時」へ複製してから書く（新しい3つまで残す）。
    /// 複製もできないとき（まだ使用中など）は例外のまま返し、書き込みは見送られる（呼び出し側が少し待って再試行する）
    /// </summary>
    private static void BackupIfUnreadable(string path)
    {
        var full = Path.GetFullPath(path);
        lock (Gate) { if (!Unreadable.Contains(full)) return; }
        if (File.Exists(path))
        {
            var name = Path.GetFileName(path);
            var dir = Path.GetDirectoryName(full)!;
            File.Copy(path, $"{path}.unread-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
            try
            {
                foreach (var old in Directory.GetFiles(dir, name + ".unread-*")
                             .OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepBad))
                    try { File.Delete(old); } catch (Exception ignoredExU1) { Program.LogIgnored("JsonFile.BackupIfUnreadable", ignoredExU1); }
                Program.AppendLogLimited(Path.Combine(dir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {name} を読み込めないまま保存しようとしたため、元のファイルを「{name}.unread-日時」へ複製してから書きました\r\n\r\n");
            }
            catch (Exception ignoredExU2) { Program.LogIgnored("JsonFile.BackupIfUnreadable", ignoredExU2); }
        }
        lock (Gate) Unreadable.Remove(full);
    }

    /// <summary>保存先（フルパス）ごとの書き込み順の鍵。Windows のパスは大文字小文字を区別しない</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> PathLocks
        = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>文字列を UTF-8（BOM なし）で、WriteAtomic と同じ方法で保存する</summary>
    public static void WriteAtomic(string path, string text) => WriteAtomic(path, new UTF8Encoding(false).GetBytes(text));

    /// <summary>文字列を、指定した文字コード（BOM の有無も含む）で、WriteAtomic と同じ方法で保存する</summary>
    public static void WriteAtomic(string path, string text, Encoding encoding)
        => WriteAtomic(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);

    /// <summary>
    /// 書き出しを別の部品（WebView2 の PDF 出力など）に任せるときの WriteAtomic。
    /// writeTemp には一時ファイルのパスを渡すので、そこへ書き出して、成功したら true を返す。
    /// 書き終えた一時ファイルをディスクまで書き出してから置き換える。失敗したときは一時ファイルを消して、元のファイルはそのまま残す
    /// </summary>
    public static async Task WriteAtomicAsync(string path, Func<string, Task<bool>> writeTemp)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        // 一時ファイルの名前は固定なので、同じ保存先への書き込みが重なると、後から来た側の失敗の後始末で
        // 先に書いていた側の一時ファイルまで消してしまう。保存先ごとに順番を待たせる（await をまたぐので lock ではなく SemaphoreSlim）
        var gate = AsyncPathLocks.GetOrAdd(Path.GetFullPath(path), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (!await writeTemp(tmp)) throw new IOException("ファイルを書き出せませんでした。");
            await Task.Run(() =>
            {
                using (var fs = new FileStream(tmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) fs.Flush(true);
                File.Move(tmp, path, overwrite: true);
            });
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception ignoredEx) { Program.LogIgnored("JsonFile.WriteAtomicAsync", ignoredEx); }
            throw;
        }
        finally { gate.Release(); }
    }

    /// <summary>WriteAtomicAsync 用の、保存先（フルパス）ごとの順番待ち</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> AsyncPathLocks
        = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>ファイルの中身を読む。他のプログラムが一時的に使っているときは、少し待って読み直す</summary>
    public static string ReadAllText(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            // ファイルが無いときは待っても現れないので、すぐ例外を返す（使用中のときだけ読み直す）
            catch (IOException ex) when (attempt < 3 && ex is not FileNotFoundException and not DirectoryNotFoundException) { Thread.Sleep(100); }
        }
    }

    /// <summary>
    /// 読み込みに失敗したファイルを、別名で取っておく。移したら true。
    /// 例外が IOException / UnauthorizedAccessException のとき（壊れていない）は何もしない
    /// </summary>
    public static bool Quarantine(string path, Exception ex)
    {
        if (ex is IOException or UnauthorizedAccessException)
        {
            // 読めなかっただけで壊れてはいない。ただし呼び出し側は空の内容で始めるので、あとの保存で元のファイルが
            // 上書きされないよう印を付ける（ファイルが無いだけのときは、失う物がないので付けない）
            if (ex is not (FileNotFoundException or DirectoryNotFoundException))
            {
                try { lock (Gate) Unreadable.Add(Path.GetFullPath(path)); } catch (Exception ignoredExU0) { Program.LogIgnored("JsonFile.Quarantine", ignoredExU0); }
            }
            return false;
        }
        try
        {
            if (!File.Exists(path)) return false;
            var name = Path.GetFileName(path);
            File.Move(path, $"{path}.bad-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);

            var dir = Path.GetDirectoryName(path)!;
            foreach (var old in Directory.GetFiles(dir, name + ".bad-*")
                         .OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepBad))
                try { File.Delete(old); } catch (Exception ignoredEx1) { Program.LogIgnored("JsonFile.Quarantine", ignoredEx1); }

            lock (Gate) { if (!_quarantined.Contains(name)) _quarantined.Add(name); }
            try
            {
                Program.AppendLogLimited(Path.Combine(dir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {name} を読み込めなかったため、別名で取っておきました\r\n{ex.GetBaseException().Message}\r\n\r\n");
            }
            catch (Exception ignoredEx2) { Program.LogIgnored("JsonFile.Quarantine", ignoredEx2); }
            return true;
        }
        catch (Exception ignoredEx3) { Program.LogIgnored("JsonFile.Quarantine", ignoredEx3); return false; }
    }

    /// <summary>退避したファイルの名前を取り出す（取り出すと空になる。知らせるのは1回だけにするため）</summary>
    public static List<string> TakeQuarantined()
    {
        lock (Gate)
        {
            var list = _quarantined.ToList();
            _quarantined.Clear();
            return list;
        }
    }
}
