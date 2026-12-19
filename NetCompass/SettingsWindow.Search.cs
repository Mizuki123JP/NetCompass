using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace NetCompass;

// 環境設定の画面の上にある「設定を検索」欄。
//   ・項目の集め方は、クイックコマンドからのジャンプ（SettingsWindow.Jump.cs の Enumerate）と同じ。設定項目が増えても自動で追従する
//   ・何も隠さない。一致した項目があるカテゴリを右側に出し、その位置まで画面を進めて、枠で目立たせる（Enter / ▼ で次、Shift+Enter / ▲ で前）
//   ・空白区切りで AND 検索。全角/半角・大文字小文字・ひらがな/カタカナの違いは区別しない（見出しの名前も対象）
public partial class SettingsWindow
{
    private const CompareOptions SearchLoose =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    private readonly List<(string Section, string Label, FrameworkElement Target)> _searchHits = new();
    private int _searchIndex = -1;
    private bool _showingHit;   // 検索の一致を表示している最中（カテゴリの切り替えで、枠を二重に付けないため）
    private Adorner? _hitAdorner;
    private FrameworkElement? _hitAdornerTarget;

    /// <summary>一致した項目を囲む、半透明の枠</summary>
    private sealed class HitAdorner : Adorner
    {
        private static readonly Brush FillBrush = Freeze(new SolidColorBrush(Color.FromArgb(48, 255, 170, 0)));
        private static readonly Pen EdgePen = new(Freeze(new SolidColorBrush(Color.FromArgb(230, 230, 140, 0))), 1.5);

        static HitAdorner() { if (EdgePen.CanFreeze) EdgePen.Freeze(); }
        private static Brush Freeze(Brush b) { b.Freeze(); return b; }

        public HitAdorner(UIElement adorned) : base(adorned) { IsHitTestVisible = false; }

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            dc.DrawRoundedRectangle(FillBrush, EdgePen, new Rect(-3, -1, size.Width + 6, size.Height + 2), 3, 3);
        }
    }

    private void SettingsSearch_TextChanged(object s, TextChangedEventArgs e)
    {
        var q = SettingsSearchBox.Text;
        SettingsSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearHitAdorner();
        _searchHits.Clear();
        _searchIndex = -1;

        var words = q.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) { SettingsSearchStatus.Text = ""; UpdateCategoryCounts(searching: false); return; }

        try
        {
            var ci = CultureInfo.CurrentCulture.CompareInfo;
            foreach (var it in Enumerate(SettingsRoot, includeButtons: true))
            {
                if (!IsShownIgnoringPage(it.Target)) continue;   // 他のカテゴリにあるだけの項目は対象（カテゴリの切り替えで隠れているだけ）
                var text = it.Section + " " + it.Label;
                if (words.All(w => ci.IndexOf(text, w, SearchLoose) >= 0))
                    _searchHits.Add((it.Section, it.Label, it.Target));
            }
        }
        catch (Exception ex) { Program.LogIgnored("SettingsWindow.Search", ex); }

        UpdateCategoryCounts(searching: true);
        if (_searchHits.Count == 0) { SettingsSearchStatus.Text = "見つかりません"; return; }
        ShowSearchHit(0);
    }

    private void ShowSearchHit(int index)
    {
        ClearHitAdorner();
        if (index < 0 || index >= _searchHits.Count) { _searchIndex = -1; return; }
        _searchIndex = index;
        var hit = _searchHits[index];

        _showingHit = true;
        try
        {
            ShowPageOf(hit.Target);   // 項目があるカテゴリを、右側に出す
            UpdateLayout();
            // 項目の少し上が見える位置まで進める（無理なときは、見える位置まででよい）
            try
            {
                var y = hit.Target.TranslatePoint(new Point(0, 0), SettingsScroll).Y;
                SettingsScroll.ScrollToVerticalOffset(Math.Max(0, SettingsScroll.VerticalOffset + y - 16));
            }
            catch (InvalidOperationException) { hit.Target.BringIntoView(); }

            AttachHitAdorner(hit.Target);
        }
        catch (Exception ex) { Program.LogIgnored("SettingsWindow.ShowSearchHit", ex); }
        finally { _showingHit = false; }

        var where = hit.Section.Length > 0 ? hit.Section + " › " + hit.Label : hit.Label;
        SettingsSearchStatus.Text = $"{index + 1} / {_searchHits.Count}　{where}";
        SettingsSearchStatus.ToolTip = where;
    }

    /// <summary>一致した項目に枠を付ける（前の枠は外す）</summary>
    private void AttachHitAdorner(FrameworkElement target)
    {
        ClearHitAdorner();
        try
        {
            var layer = AdornerLayer.GetAdornerLayer(target);
            if (layer != null)
            {
                _hitAdorner = new HitAdorner(target);
                _hitAdornerTarget = target;
                layer.Add(_hitAdorner);
            }
        }
        catch (Exception ex) { Program.LogIgnored("SettingsWindow.AttachHitAdorner", ex); }
    }

    private void ClearHitAdorner()
    {
        try
        {
            if (_hitAdorner != null && _hitAdornerTarget != null)
                AdornerLayer.GetAdornerLayer(_hitAdornerTarget)?.Remove(_hitAdorner);
        }
        catch (Exception ex) { Program.LogIgnored("SettingsWindow.ClearHitAdorner", ex); }
        _hitAdorner = null;
        _hitAdornerTarget = null;
    }

    private void StepSearchHit(int dir)
    {
        int n = _searchHits.Count;
        if (n == 0) return;
        ShowSearchHit(((_searchIndex < 0 ? (dir > 0 ? -1 : 0) : _searchIndex) + dir + n) % n);
    }

    private void SettingsSearchNext_Click(object s, RoutedEventArgs e) => StepSearchHit(1);
    private void SettingsSearchPrev_Click(object s, RoutedEventArgs e) => StepSearchHit(-1);

    private void SettingsSearch_PreviewKeyDown(object s, KeyEventArgs e)
    {
        // Enter は、そのままだと「OK」（既定のボタン）が押されて閉じてしまうので、ここで受け止める
        if (e.Key is Key.Enter or Key.F3)
        {
            e.Handled = true;
            StepSearchHit(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        }
        else if (e.Key == Key.Escape && SettingsSearchBox.Text.Length > 0)
        {
            e.Handled = true;   // 入力があるときの Esc は、検索を消すだけ（ウィンドウは閉じない）
            SettingsSearchBox.Clear();
        }
    }

    private void SettingsWindow_PreviewKeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
        }
    }
}
