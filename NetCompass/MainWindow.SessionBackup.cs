using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

// セッションのバックアップ（ツール > セッションのバックアップ）。仕組みは SessionBackup.cs
// 一覧から選ぶと、そのときのタブ（URL・順番・グループ・ピン留め）を、タブセットと同じやり方で開く
public partial class MainWindow
{
    private void SessionBackupMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, SessionBackupMenu)) return;
        var items = SessionBackupMenu.Items;
        items.Clear();
        if (IsStealth)
        {
            AddItem(items, "（Stealth ウィンドウでは使えません）", () => { }, false);
            return;
        }

        AddItem(items, "現在のタブに名前を付けて保存(_N)...", () => _ = SaveNamedBackupAsync(null));
        items.Add(new Separator());

        var all = SessionBackup.GetAll();
        // 名前付きのものを上にまとめて、名前の順に並べる（名前で見分けて選べるように）。その下に、自動のものを新しい順に並べる
        var named = all.Where(b => b.IsNamed).OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var list = all.Where(b => !b.IsNamed).ToList();
        if (all.Count == 0)
        {
            AddItem(items, "（バックアップはまだありません）", () => { }, false);
        }
        foreach (var b in named)
        {
            var info = b;
            var sub = new MenuItem { Header = $"★ {info.Name}  ({info.Tabs})  {info.Time.ToString("M/d HH:mm")}" };
            sub.ToolTip = BackupTip(info);
            AddItem(sub.Items, "開く（現在のタブと入れ替え）(_O)", () => _ = RestoreBackupAsync(info, true));
            AddItem(sub.Items, "現在のタブに追加して開く(_A)", () => _ = RestoreBackupAsync(info, false));
            sub.Items.Add(new Separator());
            AddItem(sub.Items, "現在のタブで上書き保存(_S)", () => _ = OverwriteNamedBackupAsync(info));
            AddItem(sub.Items, "名前を変更(_R)...", () => RenameNamedBackup(info));
            AddItem(sub.Items, "このバックアップを削除(_D)", () =>
            {
                if (RetroMessage.Show(this, $"名前付きのバックアップ「{info.Name}」を削除しますか？", "セッションのバックアップ", confirm: true))
                    SessionBackup.Delete(info.Path);
            });
            items.Add(sub);
        }
        if (named.Count > 0 && list.Count > 0) items.Add(new Separator());
        foreach (var b in list)
        {
            var info = b;
            var sub = new MenuItem { Header = $"{info.Time.ToString("M/d HH:mm")}  {info.Kind}  ({info.Tabs})" };
            sub.ToolTip = string.Join("\n", info.Titles.Select(t => t.Length > 50 ? t[..50] + "…" : t))
                          + (info.Tabs > info.Titles.Count ? $"\nほか {info.Tabs - info.Titles.Count} 件" : "");
            AddItem(sub.Items, "開く（現在のタブと入れ替え）(_O)", () => _ = RestoreBackupAsync(info, true));
            AddItem(sub.Items, "現在のタブに追加して開く(_A)", () => _ = RestoreBackupAsync(info, false));
            sub.Items.Add(new Separator());
            AddItem(sub.Items, "名前を付けて残す(_K)...", () => _ = SaveNamedBackupAsync(info));
            AddItem(sub.Items, "このバックアップを削除(_D)", () => SessionBackup.Delete(info.Path));
            items.Add(sub);
        }
        if (all.Count > 0) items.Add(new Separator());
        AddItem(items, "バックアップのフォルダーを開く(_F)", SessionBackup.OpenFolder);
    }

    private static string BackupTip(SessionBackupInfo info)
        => string.Join("\n", info.Titles.Select(t => t.Length > 50 ? t[..50] + "…" : t))
           + (info.Tabs > info.Titles.Count ? $"\nほか {info.Tabs - info.Titles.Count} 件" : "");

    /// <summary>
    /// 名前を付けてバックアップを残す。source が null なら現在のタブ、あればそのバックアップの中身を残す（元のバックアップは消さない）。
    /// 同じ名前があるときは、上書きするか確かめる
    /// </summary>
    private async Task SaveNamedBackupAsync(SessionBackupInfo? source)
    {
        const string Caption = "セッションのバックアップ";
        if (source == null && (SessionStore.Peek() is not { } cur || cur.Urls.Count == 0))
        {
            RetroMessage.Show(this, "保存できるタブがありません。", Caption);
            return;
        }
        var dlg = new SessionNameWindow("名前を付けてバックアップ", "") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var name = dlg.BackupName;
        string? replace = null;
        if (SessionBackup.FindNamed(name) is { } same)
        {
            if (!RetroMessage.Show(this, $"「{same.Name}」という名前のバックアップが既にあります。上書きしますか？", Caption, confirm: true)) return;
            replace = same.Path;
        }
        bool ok = source == null
            ? await SessionBackup.SaveNamedAsync(name, SessionStore.Peek(), replace)
            : await SessionBackup.SaveNamedFromAsync(name, source.Path, replace);
        StatusText.Text = ok ? $"バックアップ「{name}」を保存しました" : "バックアップを保存できませんでした";
        if (!ok) RetroMessage.Show(this, "バックアップを保存できませんでした。", Caption);
    }

    private async Task OverwriteNamedBackupAsync(SessionBackupInfo info)
    {
        const string Caption = "セッションのバックアップ";
        var cur = SessionStore.Peek();
        if (cur == null || cur.Urls.Count == 0) { RetroMessage.Show(this, "保存できるタブがありません。", Caption); return; }
        if (!RetroMessage.Show(this, $"「{info.Name}」を、現在のタブで上書きしますか？", Caption, confirm: true)) return;
        bool ok = await SessionBackup.SaveNamedAsync(info.Name!, cur, info.Path);
        StatusText.Text = ok ? $"バックアップ「{info.Name}」を上書きしました" : "バックアップを保存できませんでした";
        if (!ok) RetroMessage.Show(this, "バックアップを保存できませんでした。", Caption);
    }

    private void RenameNamedBackup(SessionBackupInfo info)
    {
        const string Caption = "セッションのバックアップ";
        var dlg = new SessionNameWindow("バックアップの名前を変更", info.Name ?? "") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var name = dlg.BackupName;
        if (SessionBackup.FindNamed(name) is { } same && !string.Equals(same.Path, info.Path, StringComparison.OrdinalIgnoreCase))
        {
            RetroMessage.Show(this, $"「{same.Name}」という名前のバックアップが既にあります。別の名前にしてください。", Caption);
            return;
        }
        if (!SessionBackup.Rename(info.Path, name)) RetroMessage.Show(this, "名前を変更できませんでした。", Caption);
    }

    private async Task RestoreBackupAsync(SessionBackupInfo info, bool replace)
    {
        var data = SessionBackup.Load(info.Path);
        if (data == null || data.Urls.Count == 0)
        {
            RetroMessage.Show(this, "このバックアップを読み込めませんでした。", "セッションのバックアップ");
            return;
        }
        // バックアップは、保存されていたタブをそのまま戻す（about: や edge://、ポータルのタブも落とさず、保護も戻す）。
        // 「現在のタブと入れ替え」のときの確認と、入れ替え前のバックアップは、開く処理の中で行う（確認のあとに残す）
        await OpenTabSetAsync(ToTabSet(data, info.IsNamed ? "バックアップ " + info.Name : "バックアップ " + info.Time.ToString("M/d HH:mm")), replace, keepAllUrls: true);
    }

    /// <summary>保存されたセッションを、タブセットの形にする（タブセットを開く処理をそのまま使うため）</summary>
    private static TabSet ToTabSet(SessionData d, string name)
    {
        var set = new TabSet { Name = name };
        set.Groups = d.Groups.Select(g => new SessionGroup { Name = g.Name, Color = g.Color, Collapsed = g.Collapsed }).ToList();
        for (int i = 0; i < d.Urls.Count; i++)
        {
            bool pinned = d.Pinned.Contains(i);
            int g = i < d.TabGroups.Count ? d.TabGroups[i] : -1;
            set.Items.Add(new TabSetItem
            {
                Url = d.Urls[i],
                Title = i < d.Titles.Count ? d.Titles[i] : "",
                Pinned = pinned,
                Protected = d.Protected.Contains(i),
                Group = pinned || g < 0 || g >= set.Groups.Count ? -1 : g,
            });
        }
        return set;
    }

    /// <summary>タブを3つ以上まとめて閉じる前に、いまのタブの状態を残す</summary>
    private void SnapshotBeforeBulkClose(int closingCount)
    {
        if (!IsStealth && closingCount >= 3) SessionBackup.SnapshotNow();
    }
}
