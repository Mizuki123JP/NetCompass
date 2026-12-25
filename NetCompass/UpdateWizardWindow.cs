using System.Windows;
using System.Windows.Controls;

namespace NetCompass;

/// <summary>更新の進み具合を出すウィザード。閉じると、ダウンロードや更新を取りやめる</summary>
public sealed class UpdateWizardWindow : Window
{
    private readonly CancellationTokenSource _cts = new();
    private readonly TextBlock _step = new() { FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    private readonly ProgressBar _bar = new() { Height = 16, Maximum = 100 };
    private readonly Button _install;
    private readonly Button _cancel;
    private TaskCompletionSource<bool>? _ready;

    public CancellationToken Token => _cts.Token;

    public UpdateWizardWindow(Window? owner, UpdateInfo info)
    {
        var app = Application.Current;
        Style = (Style)app.FindResource("NcWindow");
        Title = "NetCompass の更新 " + info.VersionText;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        FontSize = 12;
        if (owner is { IsLoaded: true }) Attach(owner);
        WindowStartupLocation = Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "C_EEF2F8");
        SetResourceReference(FontFamilyProperty, "MainFont");

        var style = (Style)app.FindResource("DialogButton");
        _install = new Button { Content = "更新して再起動(_U)", Style = style, Visibility = Visibility.Collapsed };
        _install.Click += (_, _) => _ready?.TrySetResult(true);
        _cancel = new Button { Content = "中止(_C)", Style = style, IsCancel = true, Margin = new Thickness(4, 0, 0, 0) };
        _cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 6, 8, 6) };
        buttons.Children.Add(_install);
        buttons.Children.Add(_cancel);

        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        body.Children.Add(_step);
        body.Children.Add(_message);
        body.Children.Add(_bar);
        var band = new Border { Style = (Style)app.FindResource("Band"), Child = buttons };
        var root = new DockPanel();
        DockPanel.SetDock(band, Dock.Bottom);
        root.Children.Add(band);
        root.Children.Add(body);
        Content = root;

        Closed += (_, _) => { _cts.Cancel(); _ready?.TrySetResult(false); };
        ShowProgress(-1);
    }

    /// <summary>持ち主のウィンドウが閉じるときは、残るウィンドウへ移る（更新が黙って中止されないように）</summary>
    private void Attach(Window owner)
    {
        Owner = owner;
        System.ComponentModel.CancelEventHandler? closing = null;
        closing = (_, e) =>
        {
            if (e.Cancel || Owner != owner) return;
            var next = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w != owner && w.IsVisible);
            if (next == null) return;   // 最後のウィンドウなら、アプリと一緒に終わる
            owner.Closing -= closing;
            Attach(next);
        };
        owner.Closing += closing;
    }

    /// <summary>ダウンロードの進み具合。大きさが分からないときは percent を -1 にする</summary>
    public void ShowProgress(int percent)
    {
        _step.Text = "手順 1/3：ダウンロード";
        _message.Text = percent >= 0 ? $"更新ファイルをダウンロードしています… {percent}%" : "更新ファイルをダウンロードしています…";
        _bar.IsIndeterminate = percent < 0;
        _bar.Value = Math.Clamp(percent, 0, 100);
    }

    public void ShowVerifying()
    {
        _step.Text = "手順 2/3：確認";
        _message.Text = "署名と内容を確認しています…";
        _bar.IsIndeterminate = true;
    }

    /// <summary>終了してよいかを確かめる。「いいえ」のときは、ボタンが押されるかウィザードが閉じられるまで待つ</summary>
    public Task<bool> WaitForInstallAsync(bool ask)
    {
        if (Token.IsCancellationRequested) return Task.FromResult(false);
        _step.Text = "手順 3/3：インストール";
        _message.Text = "ダウンロードが終わりました。更新するには NetCompass の再起動が必要です。";
        _bar.IsIndeterminate = false;
        _bar.Value = 100;
        _ready = new TaskCompletionSource<bool>();
        if (ask && RetroMessage.Show(this, "NetCompass を終了して更新し、起動し直します。\n入力中の内容がある場合は、先に保存してください。\n\n今すぐ再起動しますか？", "更新の確認", confirm: true, defaultNo: true))
            _ready.TrySetResult(true);
        else
        {
            _message.Text += "\n準備ができたら「更新して再起動」を押してください。";
            _install.Visibility = Visibility.Visible;
        }
        return _ready.Task;
    }

    public void ShowInstalling()
    {
        _install.IsEnabled = _cancel.IsEnabled = false;
        _message.Text = "NetCompass を更新しています…";
    }
}
