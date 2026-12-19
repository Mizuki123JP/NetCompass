using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace NetCompass;

// ショートカット キーのカスタマイズ（v1.8.3）。対象はクイックコマンドの一覧そのもの（MainWindow.CommandPalette.cs）なので、
// メニューに機能を足せば、自動で割り当ての対象になる
public partial class MainWindow
{
    private readonly Dictionary<MenuItem, string> _menuDefaultGestures = new();

    /// <summary>Window_PreviewKeyDown の最初に呼ぶ。割り当てたキーなら実行し、もとの動作を止めたキーなら何もしないで true</summary>
    private bool HandleCustomKeyBinding(KeyEventArgs e)
    {
        if (!KeyBindingStore.HasAny) return false;
        var g = KeyBindingStore.FromKeyEvent(e);
        if (g == null) return false;
        var id = KeyBindingStore.FindCustom(g);
        if (id != null)
        {
            e.Handled = true;
            Dispatcher.BeginInvoke(new Action(() => RunCommandById(id)), DispatcherPriority.Input);
            return true;
        }
        if (KeyBindingStore.IsSuppressed(g)) { e.Handled = true; return true; }
        return false;
    }

    private void RunCommandById(string id)
    {
        var c = BuildPaletteCommands(includeSelf: true).FirstOrDefault(x => x.Id == id);
        if (c == null) { StatusText.Text = "このショートカット キーのコマンドは、いまは使えません: " + id; return; }
        try { c.Run(); }
        catch (Exception ex) { StatusText.Text = "コマンドを実行できませんでした: " + ex.Message; }
    }

    private void KeyBindings_Click(object s, RoutedEventArgs e)
        => Dispatcher.BeginInvoke(new Action(() =>
        {
            var cmds = BuildPaletteCommands(includeSelf: true)
                .Where(c => c.Id.Length > 0)
                .GroupBy(c => c.Id).Select(g => g.First())
                .Select(c => new KeyBindingsWindow.Command(c.Id, c.PathText, c.Title, c.DefaultShortcut))
                .ToList();
            KeyBindingsWindow.Show(this, cmds, () =>
            {
                foreach (var w in Application.Current.Windows.OfType<MainWindow>()) w.ApplyMenuShortcuts();
            });
        }), DispatcherPriority.Background);

    /// <summary>「ショートカット キー一覧」の先頭に出す、変更したキーの一覧（変更が無ければ空）</summary>
    private static string CustomShortcutsText()
    {
        var data = App.Settings.Data.KeyBindings;
        if (data.Count == 0) return "";
        var sb = new System.Text.StringBuilder("【変更したキー】（ヘルプ → ショートカット キーのカスタマイズ。以下の一覧のもとのキーより優先されます）\n");
        foreach (var (id, b) in data.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            sb.Append(b.Keys.Length > 0 ? b.Keys : "（なし）").Append("  ").Append(id).Append('\n');
        return sb.Append("\n【もとの割り当て】\n").ToString();
    }

    /// <summary>メニューに出るショートカット キーの表示を、割り当てに合わせる</summary>
    private void ApplyMenuShortcuts()
    {
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = new List<string>();
        foreach (var top in MainMenu.Items.OfType<MenuItem>()) Walk(top);

        void Walk(MenuItem mi)
        {
            if (mi.Header is not string raw) return;
            var name = CleanMenuText(raw);
            if (name.Length == 0 || (mi.Tag as string) == "dyn") return;
            if (mi.HasItems)
            {
                if (IsDynamicPaletteMenu(mi)) return;
                path.Add(name);
                foreach (var child in mi.Items.OfType<MenuItem>()) Walk(child);
                path.RemoveAt(path.Count - 1);
                return;
            }
            if (!_menuDefaultGestures.TryGetValue(mi, out var def))
                _menuDefaultGestures[mi] = def = mi.InputGestureText ?? "";
            var id = PaletteId(string.Join(" › ", path), name);
            if (seen.TryGetValue(TrimDots(name), out var first)) id = first;   // 同じ名前の項目は、クイックコマンドと同じく最初のものにそろえる
            else seen[TrimDots(name)] = id;
            mi.InputGestureText = KeyBindingStore.Effective(id, def);
        }
    }
}
