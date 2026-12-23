using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NetCompass;

// 「メニューバーを隠す」（v1.10.5）。隠している間は、Alt キーだけを押して離すと出て、もう一度押すか、ほかの場所に移ると隠れる。
// ページ（WebView2）にフォーカスがあると、WPF 標準の Alt・Alt+F の処理は働かないので、隠していないときも含めて、ここで受け持つ。
// Alt の単体押しは、実際のキーの状態を見張って判定する
public partial class MainWindow
{
    /// <summary>いまのテーマでメニューバーを隠す設定か（MetroUI と、それ以外で別々に覚える）</summary>
    private static bool MenuBarHidden
        => ThemeManager.IsMetro ? App.Settings.Data.HideMenuBarMetro : App.Settings.Data.HideMenuBar;

    private DispatcherTimer? _menuKeyTimer;   // ウィンドウが手前にある間だけ動かす
    private bool _menuPeek;                   // Alt で一時的に出している
    private bool _menuPeekOpenedFsBars;       // 全画面で、Alt のためにバー全体を出した
    private IInputElement? _menuPrevFocus;    // 出す前にフォーカスがあった所
    private long _menuPeekSince;
    private bool _menuOutsidePress;           // 出している間に、メニューバーの外でマウスを押した
    private bool _altDown;                    // Alt を押している
    private bool _altSpoiled;                 // ほかのキーやマウスと一緒に使ったので、単体押しではない
    private int _menuAnimId;                  // 古いアニメーションの完了通知を無視するための番号

    private void InitMenuBar()
    {
        ThemeManager.Changed += ApplyMenuBarVisibility;
        Closed += (_, _) => ThemeManager.Changed -= ApplyMenuBarVisibility;
        Activated += (_, _) =>
        {
            if (IsAltDown()) { _altDown = true; _altSpoiled = true; }   // Alt+Tab で戻ってきた直後の Alt は数えない
            UpdateMenuKeyTimer();
        };
        Deactivated += (_, _) =>
        {
            _menuKeyTimer?.Stop();
            _altDown = _altSpoiled = false;
            HideMenuPeek(animate: false, restoreFocus: false);
        };
        PreviewMouseWheel += (_, _) => { if (IsAltDown()) _altSpoiled = true; };
        PreviewKeyUp += (_, e) => { if (IsAltKey(e)) e.Handled = true; };   // WPF 標準の Alt の処理と重ならないように
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(MenuKeyHook);
        MainMenu.AddHandler(MenuItem.ClickEvent, new RoutedEventHandler(MenuBarItem_Click));
        ApplyMenuBarVisibility();
    }

    /// <summary>Alt を離したときに Windows がウィンドウのシステム メニューの操作に入らないようにする（Alt+Space は残す）</summary>
    private IntPtr MenuKeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SYSCOMMAND = 0x0112, SC_KEYMENU = 0xF100;
        if (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_KEYMENU && lParam == IntPtr.Zero) handled = true;
        // タブを閉じた直後など、どこにもフォーカスが無い間のキー入力は、Alt なしでも WM_SYSCHAR として届き、
        // そのままだと Windows の警告音が鳴る。Alt を押していないもの（lParam の 29 ビット目が 0）は、ここで捨てる
        const int WM_SYSCHAR = 0x0106;
        if (msg == WM_SYSCHAR && (lParam.ToInt64() & (1L << 29)) == 0) handled = true;
        return IntPtr.Zero;
    }

    /// <summary>設定・テーマ・全画面の切り替えに合わせて、メニューバーの出し方をそろえる</summary>
    private void ApplyMenuBarVisibility()
    {
        bool hide = MenuBarHidden;
        HideMenuBarMenu.IsChecked = hide;
        MenuMoreBtn.Visibility = hide && App.Settings.Data.ShowMenuMoreButton ? Visibility.Visible : Visibility.Collapsed;
        _menuPeek = false;
        StopMenuAnim();
        bool full = WindowStyle == WindowStyle.None;
        MenuBarBorder.Visibility = hide || (full && !_fsBarsShown) ? Visibility.Collapsed : Visibility.Visible;
        UpdateMenuKeyTimer();
    }

    private void HideMenuBar_Click(object s, RoutedEventArgs e)
    {
        bool hide = ((MenuItem)s).IsChecked;
        if (ThemeManager.IsMetro) App.Settings.Data.HideMenuBarMetro = hide;
        else App.Settings.Data.HideMenuBar = hide;
        App.Settings.Save();
        foreach (var w in Application.Current.Windows.OfType<MainWindow>()) w.ApplyMenuBarVisibility();
        StatusText.Text = hide ? "メニューバーを隠しました。Alt キーを押すと表示されます" : "メニューバーを常に表示します";
    }

    private void UpdateMenuKeyTimer()
    {
        if (!IsActive || _windowClosed) { _menuKeyTimer?.Stop(); return; }
        if (_menuKeyTimer == null)
        {
            _menuKeyTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
            _menuKeyTimer.Tick += (_, _) => MenuKeyTick();
        }
        _menuKeyTimer.Start();
    }

    private static bool IsAltDown() => (NativeGetAsyncKeyState(0x12) & 0x8000) != 0;

    /// <summary>Alt 以外のキーやマウスのボタンが押されているか</summary>
    private static bool IsOtherInputDown()
    {
        for (int vk = 1; vk < 255; vk++)
        {
            // Alt 自身と、日本語キーボードで「押したまま」と残ることがあるキー（0xF0～0xF6）は除く
            if (vk is 0x12 or 0xA4 or 0xA5 or (>= 0xF0 and <= 0xF6)) continue;
            if ((NativeGetAsyncKeyState(vk) & 0x8000) != 0) return true;
        }
        return false;
    }

    private void MenuKeyTick()
    {
        if (_windowClosed || !IsActive) { _menuKeyTimer?.Stop(); return; }
        if (IsAltDown())
        {
            _altDown = true;
            if (!_altSpoiled && IsOtherInputDown()) _altSpoiled = true;
        }
        else
        {
            bool tap = _altDown && !_altSpoiled;
            _altDown = _altSpoiled = false;
            if (tap) ToggleMenuPeek();
        }

        // 出したあとは、フォーカスの有無では隠さない（ページにフォーカスが戻ると、すぐ閉じてしまうため）。
        // メニューバーの外をクリックしたときだけ、ここで隠す
        if (!_menuPeek) return;
        bool pressed = new[] { 0x01, 0x02, 0x04 }.Any(vk => (NativeGetAsyncKeyState(vk) & 0x8000) != 0);
        if (pressed)
        {
            // 「…」を押したときは、ボタンの Click で開閉するので、外側のクリックには数えない
            if (!IsCursorOnMenuBar() && !MenuMoreBtn.IsMouseOver) _menuOutsidePress = true;
        }
        else if (_menuOutsidePress)   // 離してから隠す（押している間にページがずれないように）
        {
            _menuOutsidePress = false;
            // サブメニューの中のクリックでは、サブメニューが開いたままか、項目の実行（Click）で隠れる
            if (!MainMenu.Items.OfType<MenuItem>().Any(m => m.IsSubmenuOpen)) HideMenuPeek(animate: true, restoreFocus: false);
        }
    }

    private bool IsCursorOnMenuBar()
    {
        var cur = NativeScreen.CursorPos();
        if (cur == null) return false;
        var p = MenuBarBorder.PointFromScreen(cur.Value);
        return p.X >= 0 && p.X <= MenuBarBorder.ActualWidth && p.Y >= 0 && p.Y <= MenuBarBorder.ActualHeight;
    }

    /// <summary>メニューの項目を実行したら隠す（中身のある親の項目や、開くだけの操作では隠さない）</summary>
    private void MenuBarItem_Click(object s, RoutedEventArgs e)
    {
        if (_menuPeek && e.OriginalSource is MenuItem { HasItems: false })
            Dispatcher.BeginInvoke(new Action(() => HideMenuPeek(animate: true, restoreFocus: false)), DispatcherPriority.Background);
    }

    private static bool IsAltKey(KeyEventArgs e)
    {
        var k = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        return k is Key.LeftAlt or Key.RightAlt;
    }

    /// <summary>Window_PreviewKeyDown の最初に呼ぶ。true なら、ほかのキー操作はしない</summary>
    private bool HandleMenuBarKey(KeyEventArgs e)
    {
        if (IsAltKey(e))
        {
            e.Handled = true;
            return true;
        }
        if (IsAltDown()) _altSpoiled = true;   // Alt+M などは単体押しにしない
        if (!_menuPeek && !MainMenu.IsKeyboardFocusWithin) return false;
        if (_menuPeek && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))   // Ctrl+L などを使うときは、引っ込める
        {
            HideMenuPeek(animate: true, restoreFocus: false);
            return false;
        }
        var key = e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        if (key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return false;
        // サブメニューが開いているときは、WPF のメニューに閉じてもらう
        if (!MainMenu.Items.OfType<MenuItem>().Any(m => m.IsSubmenuOpen))
        {
            if (_menuPeek) HideMenuPeek(animate: true, restoreFocus: true);
            else RestoreMenuFocus();
            e.Handled = true;
        }
        return true;
    }

    /// <summary>Alt+F などで、そのメニューを開く（ほかのショートカットに使っていないキーだけ、ここに来る）</summary>
    private bool TryOpenMenuByKey(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Alt || _htmlFsTab != null) return false;
        // ページから転送されたキーは、Key.System ではなく、そのままのキーで届くことがある
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        var name = key.ToString();
        if (name.Length != 1) return false;
        var item = MainMenu.Items.OfType<MenuItem>()
            .FirstOrDefault(m => m.Header is string h && h.Contains("_" + name, StringComparison.OrdinalIgnoreCase));
        if (item == null) return false;
        void Open() { FocusMenuItem(item); item.IsSubmenuOpen = true; }
        if (MenuBarHidden && !_menuPeek) ShowMenuPeek(Open);
        else
        {
            FsReveal();
            RememberMenuFocus();
            Open();
        }
        return true;
    }

    /// <summary>メニューの項目にフォーカスを移す。ページ（別のウィンドウ）が持っているキー入力も、こちらに移す</summary>
    private void FocusMenuItem(MenuItem? item)
    {
        if (item == null) return;
        item.Focus();
        NativeSetFocus(new WindowInteropHelper(this).Handle);
        item.Focus();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetFocus")]
    private static extern IntPtr NativeSetFocus(IntPtr hwnd);

    private void RememberMenuFocus()
    {
        if (!MainMenu.IsKeyboardFocusWithin) _menuPrevFocus = Keyboard.FocusedElement;
    }

    private void RestoreMenuFocus()
    {
        foreach (var m in MainMenu.Items.OfType<MenuItem>()) m.IsSubmenuOpen = false;
        if (_menuPrevFocus is UIElement { IsVisible: true } prev) prev.Focus();
        else _current?.WebView.Focus();
        _menuPrevFocus = null;
    }

    private void ToggleMenuPeek()
    {
        if (_htmlFsTab != null) return;
        if (!MenuBarHidden)   // 常に表示しているときは、メニューの選択と、元の場所を行き来する
        {
            if (MainMenu.IsKeyboardFocusWithin) { RestoreMenuFocus(); return; }
            FsReveal();
            RememberMenuFocus();
            FocusMenuItem(MainMenu.Items.OfType<MenuItem>().FirstOrDefault());
        }
        else if (_menuPeek)
        {
            if (Environment.TickCount64 - _menuPeekSince < 250) return;   // 出した直後の二重の反応では閉じない
            HideMenuPeek(animate: true, restoreFocus: true);
        }
        else ShowMenuPeek();
    }

    private void MenuMore_Click(object s, RoutedEventArgs e)
    {
        _menuPeekSince = 0;   // ボタンで閉じるときは、すぐの押し直しでも受け付ける
        ToggleMenuPeek();
    }

    private void ShowMenuPeek(Action? shown = null)
    {
        if (!MenuBarHidden || _htmlFsTab != null) return;   // 動画などの全画面中は出さない
        _menuPrevFocus = Keyboard.FocusedElement;
        _menuPeek = true;
        _menuPeekSince = Environment.TickCount64;
        _menuOutsidePress = false;
        _menuPeekOpenedFsBars = WindowStyle == WindowStyle.None && !_fsBarsShown;
        Action done = shown ?? (() => FocusMenuItem(MainMenu.Items.OfType<MenuItem>().FirstOrDefault()));
        if (_menuPeekOpenedFsBars)
        {
            SetFsBars(true, animate: true);   // 全画面では、いつものバーと一緒に出す
            Dispatcher.BeginInvoke(done, DispatcherPriority.ApplicationIdle);
        }
        else AnimateMenuIn(done);
    }

    private void HideMenuPeek(bool animate, bool restoreFocus)
    {
        if (!_menuPeek) return;
        _menuPeek = false;
        bool hadFocus = MainMenu.IsKeyboardFocusWithin;
        foreach (var m in MainMenu.Items.OfType<MenuItem>()) m.IsSubmenuOpen = false;
        if (restoreFocus && hadFocus)
        {
            if (_menuPrevFocus is UIElement { IsVisible: true } prev) prev.Focus();
            else _current?.WebView.Focus();
        }
        _menuPrevFocus = null;
        if (_menuPeekOpenedFsBars && WindowStyle == WindowStyle.None) SetFsBars(false, animate);
        else if (animate) AnimateMenuOut();
        else { StopMenuAnim(); MenuBarBorder.Visibility = Visibility.Collapsed; }
        _menuPeekOpenedFsBars = false;
    }

    // ───────── アニメーション ─────────

    private void StopMenuAnim()
    {
        _menuAnimId++;
        MenuBarBorder.BeginAnimation(MarginProperty, null);
        MenuBarBorder.BeginAnimation(HeightProperty, null);
        MenuBarBorder.BeginAnimation(OpacityProperty, null);
        MenuBarBorder.RenderTransform = Transform.Identity;
        MenuBarBorder.ClipToBounds = false;
        if (MenuBarBorder.Parent is UIElement root) root.ClipToBounds = false;
        foreach (var m in MainMenu.Items.OfType<MenuItem>())
        {
            m.BeginAnimation(OpacityProperty, null);
            m.RenderTransform = Transform.Identity;
        }
    }

    private double PrepareMenuBar()
    {
        StopMenuAnim();
        MenuBarBorder.Visibility = Visibility.Visible;
        MenuBarBorder.UpdateLayout();
        return MenuBarBorder.ActualHeight;
    }

    private void AnimateMenuIn(Action done)
    {
        double h = PrepareMenuBar();
        if (!SystemParameters.ClientAreaAnimation || h < 1)   // Windows の「アニメーションで表示する」がオフのときは、すぐに出す
        {
            Dispatcher.BeginInvoke(done, DispatcherPriority.ApplicationIdle);
            return;
        }
        int id = _menuAnimId;
        void Finish(object? s, EventArgs e)
        {
            if (id != _menuAnimId) return;
            StopMenuAnim();
            if (_menuPeek) done();
        }

        if (ThemeManager.IsMetro && App.Settings.Data.MetroMenuStagger)
        {
            // MetroUI（Windows 8 風）：帯が勢いよく開き、項目が右から少しずつ遅れて、すべり込みながら現れる
            var ease = new ExponentialEase { Exponent = 6, EasingMode = EasingMode.EaseOut };
            MenuBarBorder.ClipToBounds = true;
            MenuBarBorder.BeginAnimation(HeightProperty, new DoubleAnimation(0, h, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
            var last = new DoubleAnimation(0, h, TimeSpan.Zero);   // 完了を知るための目印
            int i = 0;
            foreach (var m in MainMenu.Items.OfType<MenuItem>())
            {
                var delay = TimeSpan.FromMilliseconds(40 + 25 * i++);
                var move = new TranslateTransform(40, 0);
                m.RenderTransform = move;
                move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimationUsingKeyFrames
                {
                    KeyFrames =
                    {
                        new DiscreteDoubleKeyFrame(40, KeyTime.FromTimeSpan(TimeSpan.Zero)),
                        new DiscreteDoubleKeyFrame(40, KeyTime.FromTimeSpan(delay)),
                        new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(delay + TimeSpan.FromMilliseconds(330)), ease),
                    }
                });
                var fade = new DoubleAnimationUsingKeyFrames
                {
                    KeyFrames =
                    {
                        new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)),
                        new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(delay)),
                        new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(delay + TimeSpan.FromMilliseconds(170))),
                    }
                };
                last.Duration = delay + TimeSpan.FromMilliseconds(330);
                m.BeginAnimation(OpacityProperty, fade);
            }
            last.From = last.To = 1;
            last.Completed += Finish;
            MenuBarBorder.BeginAnimation(OpacityProperty, last);
        }
        else if (ThemeManager.IsMetro) SlideAppBar(-h, 0, h, Finish);
        else SlideMenu(-h, 0, h, Finish);   // 全画面のバーと同じく、上からスッと下ろす
    }

    private void AnimateMenuOut()
    {
        double now = MenuBarBorder.Margin.Bottom;   // 出てくる途中なら、その位置から戻る
        double shownHeight = MenuBarBorder.ActualHeight;
        double h = PrepareMenuBar();
        if (!SystemParameters.ClientAreaAnimation || h < 1) { MenuBarBorder.Visibility = Visibility.Collapsed; return; }
        int id = _menuAnimId;
        void Finish(object? s, EventArgs e)
        {
            if (id != _menuAnimId) return;
            MenuBarBorder.Visibility = Visibility.Collapsed;
            StopMenuAnim();
        }

        if (ThemeManager.IsMetro && App.Settings.Data.MetroMenuStagger)
        {
            var time = TimeSpan.FromMilliseconds(160);
            var ease = new ExponentialEase { Exponent = 4, EasingMode = EasingMode.EaseOut };
            MenuBarBorder.ClipToBounds = true;
            foreach (var m in MainMenu.Items.OfType<MenuItem>())
                m.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(100)));
            var close = new DoubleAnimation(Math.Min(h, shownHeight > 0 ? shownHeight : h), 0, time) { EasingFunction = ease };
            close.Completed += Finish;
            MenuBarBorder.BeginAnimation(HeightProperty, close);
        }
        else if (ThemeManager.IsMetro) SlideAppBar(Math.Max(-h, Math.Min(0, now)), -h, h, Finish);
        else SlideMenu(Math.Max(-h, Math.Min(0, now)), -h, h, Finish);
    }

    /// <summary>
    /// Windows 8 のアプリバー風：帯全体を、上の端からまとめて出し入れする。
    /// 時間と緩急は WinJS の showEdgeUI / hideEdgeUI と同じ（367ms、cubic-bezier(0.1, 0.9, 0.2, 1)）
    /// </summary>
    private void SlideAppBar(double from, double to, double h, EventHandler completed)
    {
        var time = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(367));
        var start = KeyTime.FromTimeSpan(TimeSpan.Zero);
        var spline = new KeySpline(0.1, 0.9, 0.2, 1);
        if (MenuBarBorder.Parent is UIElement root) root.ClipToBounds = true;   // タイトルバーに重ならないように
        var move = new TranslateTransform(0, from);
        MenuBarBorder.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimationUsingKeyFrames
        {
            KeyFrames = { new DiscreteDoubleKeyFrame(from, start), new SplineDoubleKeyFrame(to, time, spline) }
        });
        var margin = new ThicknessAnimationUsingKeyFrames
        {
            KeyFrames =
            {
                new DiscreteThicknessKeyFrame(new Thickness(0, 0, 0, from), start),
                new SplineThicknessKeyFrame(new Thickness(0, 0, 0, to), time, spline),
            }
        };
        margin.Completed += completed;
        MenuBarBorder.BeginAnimation(MarginProperty, margin);
    }

    /// <summary>from / to は、隠れている分の高さ（0 = 完全に出ている、-h = 完全に隠れている）</summary>
    private void SlideMenu(double from, double to, double h, EventHandler completed)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(1, FsSlideMs * Math.Abs(to - from) / h));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (MenuBarBorder.Parent is UIElement root) root.ClipToBounds = true;   // タイトルバーに重ならないように
        var move = new TranslateTransform(0, from);
        MenuBarBorder.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, to, time) { EasingFunction = ease });
        var margin = new ThicknessAnimation(new Thickness(0, 0, 0, from), new Thickness(0, 0, 0, to), time) { EasingFunction = ease };
        margin.Completed += completed;
        MenuBarBorder.BeginAnimation(MarginProperty, margin);
    }
}
