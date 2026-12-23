using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NetCompass;

/// <summary>タブグループの名前と色を決める小さな画面（新規作成・変更）</summary>
public partial class GroupEditWindow : Window
{
    public string GroupName { get; private set; } = "";
    public string GroupColor { get; private set; }
    private bool _sync;

    public GroupEditWindow(string caption, string name, string colorHex)
    {
        InitializeComponent();
        Title = caption;
        NameBox.Text = name;
        var initialColor = TabGroup.TryParse(colorHex, out _) ? colorHex.Trim() : TabGroup.Palette[1].Hex;
        GroupColor = initialColor;
        foreach (var (n, hex) in TabGroup.Palette)
        {
            var sw = new Border
            {
                Width = 24, Height = 24, Margin = new Thickness(0, 0, 6, 4),
                Background = TabGroup.MakeBrush(hex), Cursor = Cursors.Hand, ToolTip = n, Tag = hex,
                BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
            };
            sw.SetResourceReference(Border.CornerRadiusProperty, "NcSwatchRadius");
            sw.MouseLeftButtonDown += (_, _) => SetColor(hex);
            Swatches.Children.Add(sw);
        }
        SetColor(initialColor);
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void SetColor(string hex)
    {
        _sync = true;
        HexBox.Text = hex;
        _sync = false;
        Apply(hex);
    }

    private void Apply(string hex)
    {
        if (!TabGroup.TryParse(hex, out _)) return;
        GroupColor = hex.Trim();
        Preview.Background = TabGroup.MakeBrush(GroupColor);
        foreach (Border sw in Swatches.Children)
            sw.BorderBrush = string.Equals((string)sw.Tag, GroupColor, StringComparison.OrdinalIgnoreCase)
                ? Brushes.Black : Brushes.Transparent;
    }

    private void HexBox_TextChanged(object s, TextChangedEventArgs e)
    {
        if (!_sync) Apply(HexBox.Text);
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        if (!TabGroup.TryParse(HexBox.Text, out _)) { HexBox.Focus(); HexBox.SelectAll(); return; }
        GroupName = NameBox.Text.Trim();
        DialogResult = true;
    }
}
