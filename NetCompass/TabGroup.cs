using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace NetCompass;

/// <summary>タブグループ（名前・色・折りたたみの状態）。同じグループのタブは、タブバーで隣り合って並ぶ</summary>
public class TabGroup : INotifyPropertyChanged
{
    /// <summary>あらかじめ用意した色（名前, #RRGGBB）</summary>
    public static readonly (string Name, string Hex)[] Palette =
    {
        ("グレー", "#6B7280"), ("青", "#3B82F6"), ("赤", "#EF4444"), ("黄", "#EAB308"), ("緑", "#22C55E"),
        ("ピンク", "#EC4899"), ("紫", "#8B5CF6"), ("水色", "#06B6D4"), ("オレンジ", "#F97316"),
    };

    private string _name = "";
    private string _color = Palette[1].Hex;
    private bool _collapsed;
    private int _count;

    public string Name { get => _name; set { _name = value; Changed(); Changed(nameof(Display)); Changed(nameof(ToolTipText)); } }

    /// <summary>#RRGGBB</summary>
    public string Color
    {
        get => _color;
        set { _color = TryParse(value, out _) ? value : Palette[0].Hex; Changed(); Changed(nameof(Brush)); Changed(nameof(TextBrush)); }
    }

    public bool Collapsed { get => _collapsed; set { _collapsed = value; Changed(); Changed(nameof(Display)); } }

    /// <summary>グループ内のタブの数（MainWindow が数え直す）</summary>
    public int Count { get => _count; set { if (_count == value) return; _count = value; Changed(); Changed(nameof(Display)); Changed(nameof(ToolTipText)); } }

    /// <summary>タブバーの見出しに出す文字（折りたたみ中は個数も付ける）</summary>
    public string Display => (_name.Length > 0 ? _name : "") + (_collapsed ? (_name.Length > 0 ? $" ({_count})" : $"{_count}") : "");

    public string ToolTipText => (_name.Length > 0 ? _name : "(名前なし)") + $" ・ {_count} 個のタブ\nクリックで折りたたみ／展開、右クリックでメニュー";

    public Brush Brush => MakeBrush(_color);

    /// <summary>見出しの文字色（明るい色の上では黒）</summary>
    public Brush TextBrush
    {
        get
        {
            if (!TryParse(_color, out var c)) return Brushes.White;
            double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
            return lum > 0.62 ? Brushes.Black : Brushes.White;
        }
    }

    public static bool TryParse(string? hex, out System.Windows.Media.Color c)
    {
        c = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try { c = (System.Windows.Media.Color)ColorConverter.ConvertFromString(hex.Trim()); return true; }
        catch (Exception ignoredEx1) { Program.LogIgnored("TabGroup.TryParse", ignoredEx1); return false; }
    }

    public static Brush MakeBrush(string hex)
    {
        var b = new SolidColorBrush(TryParse(hex, out var c) ? c : System.Windows.Media.Color.FromRgb(0x6B, 0x72, 0x80));
        b.Freeze();
        return b;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
