using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

// 色のテーマ（表示 > テーマ）。色の差し替えは ThemeManager が行い、ここは切り替えの操作と、コードで設定しているアイコンの更新を受け持つ
public partial class MainWindow
{
    private void InitTheme()
    {
        ThemeManager.Changed += RefreshThemeIcons;
        Closed += (_, _) => ThemeManager.Changed -= RefreshThemeIcons;
    }

    /// <summary>コードから設定しているアイコン（鍵・星・リーダー・あとで読む）を設定し直す</summary>
    private void RefreshThemeIcons()
    {
        try { UpdateSecurity(); UpdateStar(); UpdateReaderBtn(); } catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.Theme.RefreshThemeIcons", ignoredEx1); }
    }

    private void ThemeMenu_SubmenuOpened(object s, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, ThemeMenu)) return;
        ThemeMenu.Items.Clear();
        MenuItem? metro = null;
        foreach (var (id, name) in ThemeManager.Themes)
        {
            var themeId = id;
            var mi = new MenuItem { Header = name, IsChecked = id == ThemeManager.Current };
            mi.Click += (_, _) =>
            {
                if (themeId == "Custom") { if (!ThemeColorWindow.Show(this)) return; }
                else ThemeManager.Apply(themeId);
                App.Settings.Data.Theme = themeId;
                App.Settings.Save();
                StatusText.Text = $"テーマを「{name}」にしました";
            };
            if (!themeId.StartsWith("Metro", StringComparison.Ordinal)) { ThemeMenu.Items.Add(mi); continue; }
            if (metro == null) ThemeMenu.Items.Add(metro = new MenuItem { Header = "MetroUI" });
            mi.Header = name["MetroUI（".Length..^1];
            metro.Items.Add(mi);
            if (mi.IsChecked) metro.IsChecked = true;
        }
    }
}
