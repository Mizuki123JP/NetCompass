using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

public partial class MainWindow
{
    // ───────── Stealth（InPrivate） ─────────
    // Stealth ウィンドウのタブは、InPrivate の WebView2（Cookie・キャッシュ・履歴をディスクに残さない）で動く。
    // さらに NetCompass 側でも、履歴・セッション（タブ構成）・サイトのアイコン・パスワード/フォームの保存・
    // サイトごとの権限と拡大率の記憶・休止タブ・「終了時に削除」の対象から外している

    /// <summary>Stealth ウィンドウで URL を開く。すでに Stealth のウィンドウがあれば、そこに新しいタブで開く</summary>
    internal static void OpenInStealth(string? url = null)
    {
        var w = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(x => x.IsStealth);
        if (w == null)
        {
            new MainWindow(true, url).Show();
            return;
        }
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        _ = w.AddTabAsync(string.IsNullOrEmpty(url) ? StealthPage.Marker : url);
    }

    /// <summary>Stealth ウィンドウだと分かるよう、タイトルバーを暗い色にする</summary>
    private void TintStealthTitleBar()
    {
        try
        {
            ApplyTemplate();
            // ローカル値で色を固定すると、テンプレートの「非アクティブ時」の色が効かなくなるので、
            // アクティブ／非アクティブで付け替える（Win2000 風のときのタイトル文字・グラデーションとも矛盾しない）
            var bar = Template.FindName("PART_TitleBar", this) as Border;
            var texts = new[] { Template.FindName("TitleText", this) as TextBlock, Template.FindName("TitleTextW2k", this) as TextBlock };
            static System.Windows.Media.Brush Solid(byte r, byte g, byte b) { var br = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)); br.Freeze(); return br; }
            var on = Solid(0x2F, 0x37, 0x47); var off = Solid(0x6B, 0x74, 0x84);
            var onText = Solid(0xE4, 0xEB, 0xF5); var offText = Solid(0xB8, 0xC0, 0xCE);
            void Paint()
            {
                if (bar != null) bar.Background = IsActive ? on : off;
                foreach (var t in texts) if (t != null) t.Foreground = IsActive ? onText : offText;
            }
            Paint();
            Activated += (_, _) => Paint();
            Deactivated += (_, _) => Paint();
        }
        catch (Exception ignoredEx1) { Program.LogIgnored("MainWindow.Stealth.TintStealthTitleBar", ignoredEx1); }
    }

    /// <summary>最後の Stealth ウィンドウが閉じたら、Stealth の間だけ覚えていたものを捨てる</summary>
    private void OnStealthWindowClosed()
    {
        if (Application.Current.Windows.OfType<MainWindow>().Any(w => w != this && w.IsStealth)) return;
        _stealthPerms.Clear();
        foreach (var item in App.Downloads.Where(x => x.IsStealth).ToList())
        {
            item.Cancel();                 // 進行中のものは止める（ファイル自体は消さない）
            App.Downloads.Remove(item);
        }
    }
}
