using System.Windows;

namespace NetCompass;

/// <summary>フォルダー選択肢（コンボボックスの1行）</summary>
/// <param name="Folder">フォルダーの場所。最上位（リンクバー直下）は null</param>
public record FolderChoice(string? Folder, string Label)
{
    public const string RootLabel = "（最上位：リンクバーに表示）";

    /// <summary>最上位と、すべてのフォルダーを階層の形で並べた一覧。excludeSubtree の中は含めない</summary>
    public static List<FolderChoice> Build(string? excludeSubtree = null)
    {
        var list = new List<FolderChoice> { new(null, RootLabel) };
        void Walk(string? parent, int depth)
        {
            foreach (var f in App.Favorites.ChildFolders(parent).ToList())
            {
                if (excludeSubtree != null && FavPath.IsSameOrUnder(f, excludeSubtree)) continue;
                list.Add(new FolderChoice(f, new string(' ', depth * 3) + FavPath.NameOf(f)));
                Walk(f, depth + 1);
            }
        }
        Walk(null, 0);
        return list;
    }
}

/// <summary>お気に入り1件の名前・URL・フォルダーを編集する小さな画面</summary>
public partial class FavoriteEditWindow : Window
{
    public Favorite Result { get; private set; }

    public FavoriteEditWindow(Favorite f, string caption = "お気に入りの編集")
    {
        InitializeComponent();
        Title = caption;
        Result = f;
        TitleBox.Text = f.Title;
        UrlBox.Text = f.Url;
        BindFolders(FavPath.Normalize(f.Folder));
        Loaded += (_, _) => { TitleBox.Focus(); TitleBox.SelectAll(); };
    }

    private void BindFolders(string? select)
    {
        var choices = FolderChoice.Build();
        FolderBox.ItemsSource = choices;
        FolderBox.SelectedItem = choices.FirstOrDefault(c => c.Folder == select) ?? choices[0];
    }

    private void NewFolder_Click(object s, RoutedEventArgs e)
    {
        // 選んでいるフォルダーの中に作る
        var parent = (FolderBox.SelectedItem as FolderChoice)?.Folder;
        var dlg = new FolderNameWindow("新しいフォルダー") { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var path = App.Favorites.AddFolder(parent, dlg.FolderName);
        if (path == null)
        {
            // すでに同じ名前があるときは、そのフォルダーを選ぶ
            var existing = FavPath.Combine(parent, dlg.FolderName);
            if (App.Favorites.Folders.Contains(existing)) BindFolders(existing);
            else RetroMessage.Show(this, "フォルダーを作れませんでした。", "お気に入り");
            return;
        }
        BindFolders(path);
    }

    private void Ok_Click(object s, RoutedEventArgs e)
    {
        var url = UrlBox.Text.Trim();
        if (url.Length == 0) { UrlBox.Focus(); return; }
        var title = TitleBox.Text.Trim();
        var folder = (FolderBox.SelectedItem as FolderChoice)?.Folder;
        Result = Result with { Title = title.Length == 0 ? url : title, Url = url, Folder = folder };
        DialogResult = true;
    }
}
