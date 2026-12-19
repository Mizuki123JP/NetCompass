using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace NetCompass;

/// <summary>ページが出すダイアログ（alert / confirm / prompt / 離れる確認）と、小窓の右クリックメニューを NetCompass の見た目にする</summary>
public static class WebViewUi
{
    private sealed class State { public int Count; public bool Muted; }
    private static readonly ConditionalWeakTable<CoreWebView2, State> States = new();

    /// <summary>開かせないブラウザー内部ページ（edge://flags や chrome://downloads など）</summary>
    public static bool IsBlockedPage(string? uri)
        => uri != null && (uri.StartsWith("edge:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("chrome:", StringComparison.OrdinalIgnoreCase));

    /// <summary>最初の移動より前に呼ぶ。同じ core には1回だけ付く。持ち主のウィンドウは、そのとき WebView がある場所</summary>
    public static void AttachDialogs(WebView2 web)
    {
        var core = web.CoreWebView2;
        if (core == null || States.TryGetValue(core, out _)) return;
        var state = new State();
        States.Add(core, state);
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.NavigationStarting += (_, e) =>
        {
            if (IsBlockedPage(e.Uri)) { e.Cancel = true; return; }
            state.Count = 0; state.Muted = false;
        };
        core.ScriptDialogOpening += (_, e) =>
        {
            var deferral = e.GetDeferral();
            // イベントの中では画面を出さない（WebView2 が固まらないように）
            web.Dispatcher.BeginInvoke(new Action(() =>
            {
                try { Show(web, e, state); }
                catch (Exception ex) { Program.LogIgnored("WebViewUi.ScriptDialog", ex); }
                finally
                {
                    try { deferral.Complete(); } catch (Exception ex) { Program.LogIgnored("WebViewUi.ScriptDialog.Complete", ex); }
                }
            }));
        };
    }

    private static void Show(WebView2 web, CoreWebView2ScriptDialogOpeningEventArgs e, State state)
    {
        var owner = Window.GetWindow(web);
        if (state.Muted || owner is not { IsVisible: true }) return;   // 返事をしない＝キャンセル
        var app = Application.Current;
        var kind = e.Kind;
        bool leave = kind == CoreWebView2ScriptDialogKind.Beforeunload;
        var win = new Window
        {
            Style = (Style)app.FindResource("NcWindow"), Title = SiteStore.OriginOf(e.Uri) is { Length: > 0 } o ? o : "NetCompass",
            SizeToContent = SizeToContent.WidthAndHeight, MinWidth = 340, MaxWidth = 540, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, FontSize = 12,
        };
        win.SetResourceReference(Window.BackgroundProperty, "C_EEF2F8");
        win.SetResourceReference(Window.FontFamilyProperty, "MainFont");

        var body = new StackPanel { Margin = new Thickness(22, 20, 22, 16), MaxWidth = 480 };
        var message = leave ? "このページを離れますか？\n入力した内容は保存されない場合があります。" : e.Message;
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
        });
        TextBox? input = null;
        if (kind == CoreWebView2ScriptDialogKind.Prompt)
        {
            input = new TextBox { Text = e.DefaultText, Margin = new Thickness(0, 10, 0, 0), MinWidth = 300 };
            body.Children.Add(input);
        }
        CheckBox? mute = null;
        if (++state.Count > 1 && !leave)   // 出し続けるページから抜けられるように
        {
            mute = new CheckBox { Content = "このページのダイアログをこれ以上表示しない", Margin = new Thickness(0, 12, 0, 0) };
            body.Children.Add(mute);
        }

        bool ok = false;
        var style = (Style)app.FindResource("DialogButton");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 6, 8, 6) };
        var yes = new Button { Content = leave ? "このページを離れる" : "OK", Style = style, IsDefault = true, IsCancel = kind == CoreWebView2ScriptDialogKind.Alert };
        yes.Click += (_, _) => { ok = true; win.Close(); };
        buttons.Children.Add(yes);
        if (kind != CoreWebView2ScriptDialogKind.Alert)
        {
            var no = new Button { Content = leave ? "このページにとどまる" : "キャンセル", Style = style, IsCancel = true, Margin = new Thickness(4, 0, 0, 0) };
            no.Click += (_, _) => win.Close();
            buttons.Children.Add(no);
        }
        var bar = new Border { Style = (Style)app.FindResource("Band"), Child = buttons };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(body);
        win.Content = root;
        if (input != null) win.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        win.ShowDialog();

        if (mute?.IsChecked == true) state.Muted = true;
        if (!ok) return;
        if (input != null) e.ResultText = input.Text;
        e.Accept();
    }

    /// <summary>ログインなどの小窓の右クリックメニュー（編集と移動だけ）</summary>
    public static void AttachBasicMenu(Window owner, CoreWebView2 core)
    {
        core.ContextMenuRequested += (_, e) =>
        {
            var deferral = e.GetDeferral();
            e.Handled = true;
            var cm = new ContextMenu { Style = (Style)owner.FindResource("NcContextMenu"), Placement = PlacementMode.MousePoint, PlacementTarget = owner };
            bool finished = false;
            void Finish(int? id = null)
            {
                if (finished) return;
                finished = true;
                if (id != null) e.SelectedCommandId = id.Value;
                deferral.Complete();
            }
            cm.Closed += (_, _) => Finish();
            foreach (var (name, header, gesture) in new[]
            {
                ("back", "戻る", "Alt+←"), ("forward", "進む", "Alt+→"), ("reload", "最新の情報に更新", "F5"),
                ("undo", "元に戻す", "Ctrl+Z"), ("cut", "切り取り", "Ctrl+X"), ("copy", "コピー", "Ctrl+C"),
                ("paste", "貼り付け", "Ctrl+V"), ("selectAll", "すべて選択", "Ctrl+A"),
            })
            {
                var item = e.MenuItems.FirstOrDefault(m => m.Name == name);
                if (item == null) continue;
                var mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = item.IsEnabled };
                int id = item.CommandId;
                mi.Click += (_, _) => Finish(id);
                cm.Items.Add(mi);
            }
            if (cm.Items.Count == 0) { Finish(); return; }
            cm.IsOpen = true;
        };
    }
}
