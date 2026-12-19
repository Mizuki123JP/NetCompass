using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NetCompass;

/// <summary>NetCompass オリジナルのタスク マネージャー（ブラウザーを構成するプロセスの一覧）</summary>
public partial class TaskManagerWindow : Window
{
    private sealed class Row
    {
        public string Name { get; set; } = "";
        public string Memory { get; set; } = "";
        public string Cpu { get; set; } = "";
        public int Pid { get; set; }
    }

    private static TaskManagerWindow? _instance;

    private readonly Func<CoreWebView2Environment?> _getEnv;
    private readonly Func<IReadOnlyList<(string Title, string Source)>> _getTabs;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _last = new();
    private bool _busy;

    public static void ShowWindow(Window? owner, Func<CoreWebView2Environment?> getEnv,
                                  Func<IReadOnlyList<(string Title, string Source)>> getTabs)
    {
        if (_instance == null)
        {
            _instance = new TaskManagerWindow(getEnv, getTabs) { Owner = owner };
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        else
        {
            if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
            _instance.Activate();
        }
    }

    private TaskManagerWindow(Func<CoreWebView2Environment?> getEnv,
                              Func<IReadOnlyList<(string Title, string Source)>> getTabs)
    {
        InitializeComponent(); WindowSizeMemory.Attach(this);
        _getEnv = getEnv;
        _getTabs = getTabs;
        _timer.Tick += (_, _) => AsyncHandler.Run(RefreshAsync, "TaskManagerWindow.Tick");
        Loaded += (_, _) => AsyncHandler.Run(async () => { await RefreshAsync(); _timer.Start(); }, "TaskManagerWindow.Loaded");
        Closed += (_, _) => _timer.Stop();
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var env = _getEnv();
            if (env == null) return;
            var infos = await env.GetProcessExtendedInfosAsync();
            var tabs = _getTabs();
            int? selectedPid = (TaskList.SelectedItem as Row)?.Pid;
            var rows = new List<Row>();
            double totalMem = 0;

            foreach (var x in infos)
            {
                var pi = x.ProcessInfo;
                string name = pi.Kind switch
                {
                    CoreWebView2ProcessKind.Browser => "ブラウザー",
                    CoreWebView2ProcessKind.Gpu => "GPU プロセス",
                    CoreWebView2ProcessKind.Utility => "ユーティリティ",
                    CoreWebView2ProcessKind.SandboxHelper => "サンドボックス ヘルパー",
                    CoreWebView2ProcessKind.Renderer => "ページ",
                    _ => "その他"
                };

                if (pi.Kind == CoreWebView2ProcessKind.Renderer)
                {
                    var titles = new List<string>();
                    foreach (var f in x.AssociatedFrameInfos)
                    {
                        var t = tabs.FirstOrDefault(t => t.Source == f.Source);
                        if (t.Source != null) titles.Add(string.IsNullOrWhiteSpace(t.Title) ? t.Source : t.Title);
                    }
                    if (titles.Count > 0) name = "タブ: " + string.Join("、", titles.Distinct());
                    else if (x.AssociatedFrameInfos.Count > 0) name = "ページ: " + x.AssociatedFrameInfos[0].Source;
                }

                string mem = "-", cpu = "-";
                try
                {
                    using var p = Process.GetProcessById(pi.ProcessId);
                    double mb = p.WorkingSet64 / 1024.0;
                    totalMem += mb;
                    mem = $"{mb:N0} K";
                    var now = DateTime.UtcNow;
                    var total = p.TotalProcessorTime;
                    if (_last.TryGetValue(pi.ProcessId, out var prev) && now > prev.At)
                    {
                        double pct = (total - prev.Cpu).TotalMilliseconds
                                     / (now - prev.At).TotalMilliseconds / Environment.ProcessorCount * 100;
                        cpu = $"{Math.Max(0, pct):0.0}%";
                    }
                    _last[pi.ProcessId] = (total, now);
                }
                catch (Exception ignoredEx1) { Program.LogIgnored("TaskManagerWindow.RefreshAsync", ignoredEx1); /* 終了済み・アクセス不可 */ }

                rows.Add(new Row { Name = name, Memory = mem, Cpu = cpu, Pid = pi.ProcessId });
            }

            TaskList.ItemsSource = rows;
            if (selectedPid != null) TaskList.SelectedItem = rows.FirstOrDefault(r => r.Pid == selectedPid);
            SummaryText.Text = $"プロセス {rows.Count} 個 / メモリ合計 {totalMem:N0} K";
        }
        catch (Exception ignoredEx2) { Program.LogIgnored("TaskManagerWindow.RefreshAsync", ignoredEx2); /* 取得に失敗したら次回に再試行 */ }
        finally { _busy = false; }
    }

    private void Kill_Click(object s, RoutedEventArgs e)
    {
        if (TaskList.SelectedItem is not Row r) return;
        try { using var p = Process.GetProcessById(r.Pid); p.Kill(); }
        catch (Exception ignoredEx3) { Program.LogIgnored("TaskManagerWindow.Kill_Click", ignoredEx3); /* すでに終了している */ }
        _ = RefreshAsync();
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();
}
