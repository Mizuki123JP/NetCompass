using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NetCompass;

/// <summary>サイト（ホスト名）ごとの favicon を保存しておく。履歴画面での表示に使う</summary>
public static class SiteIcons
{
    private static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NetCompass", "siteicons");

    private static readonly Dictionary<string, ImageSource?> Cache = new();

    private static string? HostOf(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")
            ? u.Host.ToLowerInvariant() : null;

    private static string FileOf(string host)
        => Path.Combine(Dir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(host))) + ".png");

    /// <summary>保存済みの favicon ファイルのパス（無ければ null）。ポータルページで使う</summary>
    public static string? PathFor(string? url)
    {
        var host = HostOf(url);
        if (host == null) return null;
        var path = FileOf(host);
        return File.Exists(path) ? path : null;
    }

    public static ImageSource? Get(string? url)
    {
        var host = HostOf(url);
        if (host == null) return null;
        if (Cache.TryGetValue(host, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            var path = FileOf(host);
            if (File.Exists(path))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                img = bmp;
            }
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("SiteIcons.Get", ignoredEx1); }
        Cache[host] = img;
        return img;
    }

    /// <summary>保存したアイコンをすべて消す（閲覧履歴の削除と一緒に。見たサイトの跡を残さない）</summary>
    public static void Clear()
    {
        Cache.Clear();
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var file in Directory.GetFiles(Dir, "*.png"))
                try { File.Delete(file); }
                catch (Exception ex) { Program.LogIgnored("SiteIcons.Clear", ex); }   // 1つ消せなくても、残りは消す
        }
        catch (Exception ex) { Program.LogIgnored("SiteIcons.Clear", ex); }
    }

    public static void Save(string? url, ImageSource? icon)
    {
        var host = HostOf(url);
        if (host == null || icon is not BitmapSource bmp) return;
        try
        {
            Directory.CreateDirectory(Dir);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            // 別のファイルに書いてから置き換える（途中で失敗しても、壊れた画像を残さない）
            var tmp = FileOf(host) + ".tmp";
            using (var fs = File.Create(tmp)) enc.Save(fs);
            File.Move(tmp, FileOf(host), overwrite: true);
            Cache[host] = icon;
        }
        catch (Exception ignoredEx2) { Program.LogIgnored("SiteIcons.Save", ignoredEx2); }
    }
}
