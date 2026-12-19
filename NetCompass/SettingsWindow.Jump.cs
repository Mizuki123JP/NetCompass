using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace NetCompass;

// クイックコマンド（コマンドパレット）から、環境設定の項目へジャンプするための部品。
// 項目の一覧は、環境設定の画面（XAML）を実行時にたどって作る（設定項目を足したり、名前を変えたりしても、自動で追従する）。
//   ・見出し（太字の文字と、その下の線）・チェックボックス・ラジオボタン・「ラベル → 入力欄」の組を、画面に並んでいる順に番号を付けて集める
//   ・ジャンプするときは、同じ手順でたどって、番号が同じ項目の位置まで画面を進める
public partial class SettingsWindow
{
    /// <summary>ジャンプ先の項目（Ordinal は、画面に並んでいる順の番号。Section は、その項目がある見出し）</summary>
    internal sealed record JumpItem(int Ordinal, string Section, string Label);

    /// <summary>開いたときに進める項目の番号（-1 は、進めない＝ふつうに開く）</summary>
    public int JumpOrdinal { get; set; } = -1;

    private static List<JumpItem>? _jumpItems;

    /// <summary>
    /// 環境設定の項目の一覧（最初に1回だけ作って覚える）。作るために、画面に出さない環境設定のウィンドウを1つ作って、すぐ閉じる。
    /// 作れなかったときは、空の一覧になる（その場合も、ほかのコマンドは使える）
    /// </summary>
    internal static List<JumpItem> JumpItems()
    {
        if (_jumpItems != null) return _jumpItems;
        var list = new List<JumpItem>();
        SettingsWindow? win = null;
        try
        {
            win = new SettingsWindow();
            foreach (var it in Enumerate(win.SettingsRoot)) list.Add(new JumpItem(it.Ordinal, it.Section, it.Label));
        }
        catch (Exception ex) { Program.LogIgnored("SettingsWindow.JumpItems", ex); }
        finally
        {
            try { win?.Close(); } catch (Exception ex) { Program.LogIgnored("SettingsWindow.JumpItems", ex); }
        }
        return _jumpItems = list;
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (JumpOrdinal >= 0) JumpToItem();
    }

    private void JumpToItem()
    {
        try
        {
            foreach (var it in Enumerate(SettingsRoot))
            {
                if (it.Ordinal != JumpOrdinal) continue;
                ShowPageOf(it.Target);   // 項目があるカテゴリを、右側に出す
                UpdateLayout();
                // 見出しの少し上が見える位置まで進める（無理なときは、見える位置まででよい）
                try
                {
                    var y = it.Target.TranslatePoint(new Point(0, 0), SettingsScroll).Y;
                    SettingsScroll.ScrollToVerticalOffset(Math.Max(0, SettingsScroll.VerticalOffset + y - 16));
                }
                catch (InvalidOperationException) { it.Target.BringIntoView(); }
                if (it.Target is Control c && c.Focusable) c.Focus();
                return;
            }
        }
        catch (Exception ex) { Program.LogIgnored("SettingsWindow.JumpToItem", ex); }
    }

    private static string CleanLabel(string s)
    {
        var t = Regex.Replace(s, @"\(_[A-Za-z0-9]\)", "").Replace("_", "").Trim();
        return t;
    }

    private static bool HasInput(UIElement? e, int depth = 0)
    {
        if (e == null || depth > 3) return false;
        if (e is ComboBox or TextBox or PasswordBox) return true;
        if (e is Border b) return HasInput(b.Child, depth + 1);
        if (e is Panel p) return p.Children.OfType<UIElement>().Any(c => HasInput(c, depth + 1));
        return false;
    }

    private static bool IsSectionHeader(TextBlock tb, IReadOnlyList<UIElement> siblings, int i)
        => tb.FontWeight == FontWeights.Bold && i + 1 < siblings.Count && siblings[i + 1] is Rectangle && tb.Text.Length > 0;

    /// <summary>
    /// 設定項目を、画面に並んでいる順にたどる（番号は、この順で 0 から振る）。
    /// includeButtons が true のときは、「既定のブラウザーに設定...」のような、文字の付いたボタンも集める
    /// （環境設定の検索欄だけが使う。ジャンプ用の番号がずれないよう、クイックコマンド側は false のまま）
    /// </summary>
    private static List<(int Ordinal, string Section, string Label, FrameworkElement Target)> Enumerate(Panel root, bool includeButtons = false)
    {
        var result = new List<(int, string, string, FrameworkElement)>();
        int n = 0;
        string section = "";

        void Walk(Panel panel)
        {
            var kids = panel.Children.OfType<UIElement>().ToList();
            for (int i = 0; i < kids.Count; i++)
            {
                switch (kids[i])
                {
                    case TextBlock head when IsSectionHeader(head, kids, i):
                        section = CleanLabel(head.Text);
                        result.Add((n++, "", section, head));   // 見出しそのものにも、ジャンプできる
                        break;
                    case CheckBox cb when cb.Content is string cs && CleanLabel(cs).Length > 0:
                        result.Add((n++, section, CleanLabel(cs), cb));
                        break;
                    case RadioButton rb when rb.Content is string rs && CleanLabel(rs).Length > 0:
                        result.Add((n++, section, CleanLabel(rs), rb));
                        break;
                    case TextBlock label when label.TextWrapping == TextWrapping.NoWrap && label.Text.Length is > 0 and <= 40
                                              && label.FontWeight != FontWeights.Bold && i + 1 < kids.Count && HasInput(kids[i + 1]):
                        // 「ホームページ」→ 入力欄、のような、ラベルと入力欄の組。ジャンプ先は入力欄
                        result.Add((n++, section, CleanLabel(label.Text), kids[i + 1] as FrameworkElement ?? label));
                        break;
                    case Button btn when includeButtons && btn.Content is string bs && CleanLabel(bs).Length >= 2:
                        result.Add((n++, section, CleanLabel(bs), btn));
                        break;
                    case Border b when b.Child is Panel bp:
                        Walk(bp);
                        break;
                    case Panel p:
                        Walk(p);
                        break;
                }
            }
        }

        Walk(root);
        return result;
    }
}
