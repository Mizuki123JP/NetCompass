using System.Windows;

namespace NetCompass;

/// <summary>
/// 通知領域（タスクトレイ）のアイコン。
/// ウィンドウをすべて閉じたあとも、ウォッチの確認またはNetCompassからのお知らせの受信を続けているあいだ表示する。
///  ・ダブルクリック / 「NetCompass を開く」: ウィンドウを開く（前回のタブも元に戻る）
///  ・「ウォッチを今すぐ確認」: 有効なウォッチをすぐ確認する
///  ・「終了」: NetCompass を終了する
/// WinForms の NotifyIcon を使うが、WPF と名前がぶつからないよう、ここでは名前空間まで書いて使う
/// </summary>
public static class WatchTray
{
    private static System.Windows.Forms.NotifyIcon? _icon;
    private static bool _tipShown;

    /// <summary>アイコンを出す。出せたら true（出せないときは、見えないまま動き続けないよう、呼び出し側で終了する）</summary>
    public static bool Show(bool quiet = false)
    {
        try
        {
            _icon ??= Create();
            _icon.Visible = true;
            if (quiet) _tipShown = true;   // ログイン時の自動起動では、案内は出さない
            if (!_tipShown && App.Settings.Data.WatchTrayTip)   // 案内は、環境設定でオンにしたときだけ
            {
                _tipShown = true;   // 説明は、起動してから最初の1回だけ
                _icon.ShowBalloonTip(6000, "NetCompass",
                    "バックグラウンドでウォッチの確認／NetCompassからのお知らせの受信を続けています。完全に終了するときは、このアイコンを右クリックして「終了」を選んでください。",
                    System.Windows.Forms.ToolTipIcon.Info);
            }
            return true;
        }
        catch (Exception ex)
        {
            Program.LogIgnored("WatchTray.Show", ex);
            return false;
        }
    }

    /// <summary>アイコンを隠す（ウィンドウが開いたとき）</summary>
    public static void Hide()
    {
        try { if (_icon != null) _icon.Visible = false; }
        catch (Exception ex) { Program.LogIgnored("WatchTray.Hide", ex); }
    }

    /// <summary>終了時：アイコンを片づける（片づけないと、終了後もアイコンだけが残ることがある）</summary>
    public static void Dispose()
    {
        try
        {
            if (_icon == null) return;
            _icon.Visible = false;
            _icon.Dispose();
            _icon = null;
        }
        catch (Exception ex) { Program.LogIgnored("WatchTray.Dispose", ex); }
    }

    private static System.Windows.Forms.NotifyIcon Create()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();

        var open = menu.Items.Add("NetCompass を開く(&O)");
        open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);   // 標準の操作（ダブルクリック）なので太字
        open.Click += (_, _) => App.OpenFromTray();

        var check = menu.Items.Add("ウォッチを今すぐ確認(&C)");
        check.Click += (_, _) => CheckAll();

        var announcements = menu.Items.Add("NetCompassからのお知らせを開く(&N)");
        announcements.Click += (_, _) => Application.Current?.Dispatcher.BeginInvoke(new Action(AnnouncementWindow.Open));

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var exit = menu.Items.Add("終了(&X)");
        exit.Click += (_, _) => App.QuitFromTray();

        // 開くたびに、いまのテーマに合わせる（MetroUI は白地に角のないメニュー）
        menu.Opening += (_, _) =>
        {
            if (ThemeManager.IsMetro) menu.Renderer = new System.Windows.Forms.ToolStripProfessionalRenderer(new MetroColors(ThemeManager.CurrentAccent!)) { RoundedEdges = false };
            else menu.RenderMode = System.Windows.Forms.ToolStripRenderMode.ManagerRenderMode;
        };

        var icon = new System.Windows.Forms.NotifyIcon
        {
            Text = "NetCompass（バックグラウンド処理中）",
            Icon = LoadIcon(),
            ContextMenuStrip = menu,
        };
        icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) App.OpenFromTray();
        };
        return icon;
    }

    /// <summary>MetroUI の通知領域メニューの色（ほかの MetroUI のメニューと同じ、白地・薄い灰色の枠・淡いアクセント色）</summary>
    private sealed class MetroColors : System.Windows.Forms.ProfessionalColorTable
    {
        private static readonly System.Drawing.Color White = System.Drawing.Color.White;
        private static readonly System.Drawing.Color Line = System.Drawing.Color.FromArgb(0xC6, 0xC6, 0xC6);
        private readonly System.Drawing.Color _hover;

        public MetroColors(string accent)
        {
            var a = System.Drawing.ColorTranslator.FromHtml("#" + accent.TrimStart('#'));
            int Pale(int v) => v + (int)((255 - v) * 0.78);
            _hover = System.Drawing.Color.FromArgb(Pale(a.R), Pale(a.G), Pale(a.B));
        }

        public override System.Drawing.Color ToolStripDropDownBackground => White;
        public override System.Drawing.Color ImageMarginGradientBegin => White;
        public override System.Drawing.Color ImageMarginGradientMiddle => White;
        public override System.Drawing.Color ImageMarginGradientEnd => White;
        public override System.Drawing.Color MenuBorder => Line;
        public override System.Drawing.Color MenuItemBorder => _hover;
        public override System.Drawing.Color MenuItemSelected => _hover;
        public override System.Drawing.Color MenuItemSelectedGradientBegin => _hover;
        public override System.Drawing.Color MenuItemSelectedGradientEnd => _hover;
        public override System.Drawing.Color SeparatorDark => Line;
        public override System.Drawing.Color SeparatorLight => White;
    }

    private static void CheckAll()
    {
        try { WatchService.CheckNow(WatchStore.All().Where(w => w.Enabled).Select(w => w.Id).ToList()); }
        catch (Exception ex) { Program.LogIgnored("WatchTray.CheckAll", ex); }
    }

    /// <summary>NetCompass.exe に埋め込まれたアイコン（取れなければ、Windows 標準のアイコン）</summary>
    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } ico) return ico;
        }
        catch (Exception ex) { Program.LogIgnored("WatchTray.LoadIcon", ex); }
        return System.Drawing.SystemIcons.Application;
    }
}
