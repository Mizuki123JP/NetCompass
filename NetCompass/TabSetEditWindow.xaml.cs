using System.Windows;

namespace NetCompass;

/// <summary>タブセットの名前（と、必要ならサイトのURL一覧）を入力する小さな画面</summary>
public partial class TabSetEditWindow : Window
{
    public string SetName { get; private set; } = "";
    /// <summary>入力されたURL（正規化済み・重複なし。URL欄を出さないときは空）</summary>
    public List<string> Urls { get; private set; } = new();

    private readonly bool _showUrls;

    public TabSetEditWindow(string caption, string name, IEnumerable<string>? urls)
    {
        InitializeComponent();
        Title = caption;
        NameBox.Text = name;
        _showUrls = urls != null;
        if (_showUrls)
        {
            UrlPanel.Visibility = Visibility.Visible;
            UrlBox.Text = string.Join("\r\n", urls!);
        }
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var name = FavPath.CleanName(NameBox.Text);
        if (name.Length == 0) { NameBox.Focus(); return; }
        SetName = name;
        if (_showUrls)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in UrlBox.Text.Split(new[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var u = ToUrl(raw);
                if (u != null && seen.Add(u)) Urls.Add(u);
            }
        }
        DialogResult = true;
    }

    /// <summary>入力を開けるURLにする（スキームが無ければ https:// を補う。URLに見えないものは捨てる）</summary>
    private static string? ToUrl(string s)
    {
        if (!s.Contains("://"))
        {
            // localhost・IPアドレス・「名前:ポート」は http://、それ以外のドメインは https://（UrlHelper と同じ判定）
            if (UrlHelper.LocalUrl(s) is { } local) s = local;
            else if (s.Contains('.') && UrlHelper.LooksLikeHost(s)) s = "https://" + s;
        }
        return TabSetStore.IsSavable(s) ? s : null;
    }
}
