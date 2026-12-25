using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace NetCompass;

internal sealed class MediaEntry : INotifyPropertyChanged
{
    private bool _checked;
    private BitmapSource? _thumb;
    public string Url { get; init; } = "";
    public string Kind { get; init; } = "";
    private string _name = "", _ext = "";
    public string Name { get => _name; set { _name = value; Changed(nameof(Name)); } }
    public string Ext { get => _ext; set { _ext = value; Changed(nameof(Ext)); } }
    public int W { get; set; }
    public int H { get; set; }
    public string Dimensions => W > 0 && H > 0 ? $"{W} × {H}" : "不明";
    public string ShortUrl => Url.Length > 300 ? Url[..300] + "…" : Url;
    public bool Checked { get => _checked; set { _checked = value; Changed(nameof(Checked)); } }
    public BitmapSource? Thumb { get => _thumb; set { _thumb = value; Changed(nameof(Thumb)); Changed(nameof(Dimensions)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class MediaWindow : Window
{
    private readonly List<MediaEntry> _all;
    private readonly MediaSource _src;
    private readonly bool _stealth;
    private readonly CancellationTokenSource _closed = new();
    private readonly ICollectionView _view;
    private Microsoft.Web.WebView2.Wpf.WebView2? _decoder;   // SVG・WebP・AVIF など、WPF では読めない画像を絵にするための、見えない WebView2
    private readonly SemaphoreSlim _decoderGate = new(1);

    internal MediaWindow(List<MediaEntry> entries, MediaSource src, bool stealth, string note)
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        _all = entries; _src = src; _stealth = stealth;
        _view = CollectionViewSource.GetDefaultView(_all);
        _view.Filter = o => Match((MediaEntry)o);
        MediaList.ItemsSource = _view;
        Fill(KindBox, "すべて", "画像", "動画", "音声", "ファイル");
        Fill(ShapeBox, "すべて", "横長", "縦長", "正方形");
        RefreshExts();
        foreach (var box in new[] { KindBox, ShapeBox, ExtBox }) box.SelectionChanged += (_, _) => Apply(note);
        foreach (var box in new[] { MinW, MinH, Query }) box.TextChanged += (_, _) => Apply(note);
        foreach (var e in _all) e.PropertyChanged += (_, a) => { if (a.PropertyName == "Checked") Count(); };
        AllButton.Click += (_, _) => { foreach (MediaEntry e in _view) e.Checked = true; };
        NoneButton.Click += (_, _) => { foreach (var e in _all) e.Checked = false; };
        SaveButton.Click += (_, _) => Save();
        Closed += (_, _) => { _closed.Cancel(); try { _decoder?.Dispose(); } catch (Exception ex) { Program.LogIgnored("MediaWindow.Decoder", ex); } };
        Apply(note);
        Loaded += (_, _) => AsyncHandler.Run(LoadThumbsAsync, "MediaWindow.Thumbs");
    }

    /// <summary>拡張子の絞り込みの候補を作り直す（中身から拡張子が分かったときにも呼ぶ）。選んでいたものは、残っていれば選んだままにする</summary>
    private void RefreshExts()
    {
        var keep = ExtBox.SelectedIndex > 0 ? ExtBox.SelectedItem as string : null;
        Fill(ExtBox, _all.Select(e => e.Ext).Where(x => x.Length > 0).Distinct().Order().Prepend("すべて").ToArray());
        if (keep != null) { int i = Array.IndexOf((string[])ExtBox.ItemsSource, keep); if (i > 0) ExtBox.SelectedIndex = i; }
    }

    private static void Fill(System.Windows.Controls.ComboBox box, params string[] items)
    {
        box.ItemsSource = items;
        box.SelectedIndex = 0;
    }

    private bool Match(MediaEntry e)
    {
        if (KindBox.SelectedIndex > 0 && e.Kind != (string)KindBox.SelectedItem) return false;
        if (ExtBox.SelectedIndex > 0 && e.Ext != (string)ExtBox.SelectedItem) return false;
        if (int.TryParse(MinW.Text, out var w) && e.W < w) return false;
        if (int.TryParse(MinH.Text, out var h) && e.H < h) return false;
        if (ShapeBox.SelectedIndex > 0)
        {
            if (e.W <= 0 || e.H <= 0) return false;
            int shape = e.W > e.H * 1.05 ? 1 : e.H > e.W * 1.05 ? 2 : 3;
            if (shape != ShapeBox.SelectedIndex) return false;
        }
        return Query.Text.Length == 0 || e.Name.Contains(Query.Text, StringComparison.OrdinalIgnoreCase)
            || e.Url.Contains(Query.Text, StringComparison.OrdinalIgnoreCase);
    }

    private void Apply(string note)
    {
        _view.Refresh();
        Info.Text = $"{_view.Cast<object>().Count()} / {_all.Count} 件を表示。{note}";
        Count();
    }

    // 絞り込みで隠れているものは、保存しない
    private List<MediaEntry> Selected() => _view.Cast<MediaEntry>().Where(e => e.Checked).ToList();

    private void Count()
    {
        int n = Selected().Count;
        SaveButton.Content = $"選択した {n} 件を保存...";
        SaveButton.IsEnabled = n > 0;
    }

    private async Task LoadThumbsAsync()
    {
        using var slots = new SemaphoreSlim(4);
        await Task.WhenAll(_all.Where(e => e.Kind == "画像").Take(300).Select(async e =>
        {
            await slots.WaitAsync();
            try
            {
                if (_closed.IsCancellationRequested) return;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                byte[] bytes; string mime = "";
                if (e.Url.StartsWith("data:", StringComparison.Ordinal)) bytes = MediaSource.DecodeData(e.Url);
                else
                {
                    using var resp = await _src.GetAsync(e.Url, timeout.Token);
                    if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength > 15_000_000) return;
                    mime = resp.Content.Headers.ContentType?.MediaType ?? "";
                    bytes = await resp.Content.ReadAsByteArrayAsync(timeout.Token);
                }
                // 拡張子は、URL ではなく中身で決める（URL に拡張子が無い画像や、偽の拡張子にも対応）
                string real = SniffExt(bytes, mime);
                if (real.Length > 0 && real != e.Ext && !(real == "jpg" && e.Ext == "jpeg") && !(real == "tif" && e.Ext == "tiff"))
                {
                    if (e.Ext.Length > 0 && e.Name.EndsWith("." + e.Ext, StringComparison.OrdinalIgnoreCase)) e.Name = e.Name[..^e.Ext.Length] + real;
                    else if (Path.GetExtension(e.Name).Length == 0) e.Name += "." + real;
                    e.Ext = real;
                }
                BitmapSource? thumb = null;
                if (real is "png" or "jpg" or "gif" or "bmp" or "ico" or "tif") thumb = DecodeWpf(e, bytes);
                thumb ??= await DecodeWebAsync(e, bytes, real, timeout.Token);
                if (thumb != null) e.Thumb = thumb;
            }
            catch (Exception ex) { Program.LogIgnored("MediaWindow.Thumb", ex); }
            finally { slots.Release(); }
        }));
        if (!_closed.IsCancellationRequested) { RefreshExts(); Apply(""); }
    }

    private static BitmapSource? DecodeWpf(MediaEntry e, byte[] bytes)
    {
        try
        {
            var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            if (e.W <= 0) { e.W = frame.PixelWidth; e.H = frame.PixelHeight; }
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 96;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception ex) { Program.LogIgnored("MediaWindow.DecodeWpf", ex); return null; }   // WebView2 のほうで試す
    }

    /// <summary>見えない WebView2 に絵を描かせて、小さな PNG にして受け取る（SVG・WebP・AVIF など）</summary>
    private async Task<BitmapSource?> DecodeWebAsync(MediaEntry e, byte[] bytes, string ext, CancellationToken ct)
    {
        if (bytes.Length > 6_000_000) return null;
        await _decoderGate.WaitAsync(ct);
        try
        {
            if (_closed.IsCancellationRequested) return null;
            if (_decoder == null)
            {
                var wv = new Microsoft.Web.WebView2.Wpf.WebView2 { Width = 1, Height = 1, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
                System.Windows.Controls.DockPanel.SetDock(wv, System.Windows.Controls.Dock.Top);
                ((System.Windows.Controls.DockPanel)Content).Children.Insert(0, wv);
                await MainWindow.EnsureCoreAsync(wv, _stealth);
                wv.CoreWebView2.NavigateToString("<!doctype html><meta charset=utf-8><body></body>");
                _decoder = wv;
            }
            string mime = ext switch { "svg" => "image/svg+xml", "jpg" => "image/jpeg", "ico" => "image/x-icon", "" or "bin" => "image/*", _ => "image/" + ext };
            string js = "(async()=>{try{const b=atob('" + Convert.ToBase64String(bytes) + "'),a=new Uint8Array(b.length);"
                + "for(let i=0;i<b.length;i++)a[i]=b.charCodeAt(i);"
                + "const u=URL.createObjectURL(new Blob([a],{type:'" + mime + "'})),im=new Image();im.src=u;await im.decode();"
                + "const w=im.naturalWidth,h=im.naturalHeight,rw=w||300,rh=h||150,s=Math.min(1,96/rw),c=document.createElement('canvas');"
                + "c.width=Math.max(1,Math.round(rw*s));c.height=Math.max(1,Math.round(rh*s));"
                + "c.getContext('2d').drawImage(im,0,0,c.width,c.height);URL.revokeObjectURL(u);"
                + "return JSON.stringify({w:w,h:h,p:c.toDataURL('image/png')});}catch(x){return '';}})()";
            string raw = await _decoder.CoreWebView2.ExecuteScriptAsync(js);
            string? text = System.Text.Json.JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrEmpty(text)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (e.W <= 0) { e.W = root.GetProperty("w").GetInt32(); e.H = root.GetProperty("h").GetInt32(); }
            string png = root.GetProperty("p").GetString() ?? "";
            int comma = png.IndexOf(',');
            if (comma < 0) return null;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(Convert.FromBase64String(png[(comma + 1)..]));
            img.EndInit();
            img.Freeze();
            return img;
        }
        finally { _decoderGate.Release(); }
    }

    /// <summary>画像の中身（先頭のバイト）から拡張子を決める。分からなければ Content-Type から。それでも分からなければ空</summary>
    private static string SniffExt(byte[] b, string mime)
    {
        static bool At(byte[] x, int i, string t) { if (x.Length < i + t.Length) return false; for (int k = 0; k < t.Length; k++) if (x[i + k] != t[k]) return false; return true; }
        if (b.Length >= 4 && b[0] == 0x89 && At(b, 1, "PNG")) return "png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpg";
        if (At(b, 0, "GIF8")) return "gif";
        if (At(b, 0, "RIFF") && At(b, 8, "WEBP")) return "webp";
        if (At(b, 4, "ftyp") && (At(b, 8, "avif") || At(b, 8, "avis"))) return "avif";
        if (At(b, 0, "BM")) return "bmp";
        if (b.Length >= 4 && b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0) return "ico";
        if ((At(b, 0, "II*\0") || At(b, 0, "MM\0*"))) return "tif";
        var head = System.Text.Encoding.UTF8.GetString(b, 0, Math.Min(b.Length, 2048));
        if (head.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return "svg";
        int slash = mime.IndexOf('/');
        if (slash < 0 || !mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return "";
        var sub = mime[(slash + 1)..].ToLowerInvariant();
        int plus = sub.IndexOf('+'); if (plus >= 0) sub = sub[..plus];
        if (sub == "jpeg") sub = "jpg";
        else if (sub is "x-icon" or "vnd.microsoft.icon") sub = "ico";
        else if (sub == "tiff") sub = "tif";
        return sub.Length is > 0 and <= 5 && sub.All(char.IsAsciiLetterOrDigit) ? sub : "";
    }

    private void Save()
    {
        var picked = Selected();
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "メディアの保存先" };
        var def = App.Settings.Data.DownloadFolder;
        if (Directory.Exists(def)) dlg.InitialDirectory = def;
        if (dlg.ShowDialog(this) != true) return;
        string prefix = string.Concat(Prefix.Text.Split(Path.GetInvalidFileNameChars()));
        int number = 1, failed = 0;
        foreach (var e in picked)
        {
            try
            {
                string name = Numbered.IsChecked == true
                    ? $"{prefix}{number++:000}" + (e.Ext.Length > 0 ? "." + e.Ext : "")
                    : e.Name;
                var item = new MediaDownloadItem(_src, e.Url, MainWindow.UniquePath(Path.Combine(dlg.FolderName, name))) { IsStealth = _stealth };
                App.Downloads.Insert(0, item);   // 一覧に入れた時点で、その名前は使用中になる
                AsyncHandler.Run(item.RunAsync, "MediaWindow.Download");
            }
            catch (Exception ex) { failed++; Program.LogIgnored("MediaWindow.Save", ex); }
        }
        if (failed > 0) Info.Text = $"{failed} 件は保存を始められませんでした（ファイル名や保存先を確認してください）";
        DownloadWindow.ShowWindow(null);
    }
}
