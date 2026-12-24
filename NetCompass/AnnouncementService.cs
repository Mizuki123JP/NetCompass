using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace NetCompass;

/// <summary>NetCompassからのお知らせの HTTPS / WebSocket 受信サービス。</summary>
public static class AnnouncementService
{
    public const string ApiBaseUrl = "https://netcompass-announcer.netcompass.workers.dev";
    private static readonly Uri WebSocketUri = new("wss://netcompass-announcer.netcompass.workers.dev/ws");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly object Gate = new();
    private static CancellationTokenSource? _cts;
    private static Task? _runner;
    private static ClientWebSocket? _socket;
    private static string _status = "未接続";

    public static event Action? StatusChanged;

    public static string Status
    {
        get { lock (Gate) return _status; }
    }

    public static bool IsConnected => Status == "接続中";

    public static void Start()
    {
        if (!App.Settings.Data.AnnouncementsEnabled)
        {
            SetStatus("受信停止中");
            return;
        }

        lock (Gate)
        {
            if (_cts != null && _runner is { IsCompleted: false }) return;
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _runner = Task.Run(() => RunLoopAsync(token));
        }
    }

    public static void ApplySettings()
    {
        if (App.Settings.Data.AnnouncementsEnabled) Start();
        else Stop();
    }

    public static void Stop()
    {
        CancellationTokenSource? cts;
        ClientWebSocket? socket;
        lock (Gate)
        {
            cts = _cts;
            socket = _socket;
            _cts = null;
            _socket = null;
        }
        try { cts?.Cancel(); } catch (Exception ex) { Program.LogIgnored("AnnouncementService.Stop", ex); }
        try { socket?.Abort(); } catch (Exception ex) { Program.LogIgnored("AnnouncementService.Stop", ex); }
        try { cts?.Dispose(); } catch (Exception ex) { Program.LogIgnored("AnnouncementService.Stop", ex); }
        SetStatus("停止中");
    }

    public static async Task SyncNowAsync()
    {
        long syncStartedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            using var response = await Http.GetAsync(ApiBaseUrl + "/api/announcements?limit=100", cts.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("announcements", out var list) || list.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("サーバーからお知らせ一覧を読み取れませんでした。");
            var items = JsonSerializer.Deserialize<List<AnnouncementEntry>>(list.GetRawText(), JsonOptions) ?? new();
            foreach (var item in AnnouncementStore.MergeFromServer(items, syncStartedAt)) Notify(item);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Program.LogIgnored("AnnouncementService.SyncNow", ex);
            throw;
        }
    }

    private static async Task RunLoopAsync(CancellationToken token)
    {
        int attempt = 0;
        try
        {
            while (!token.IsCancellationRequested && App.Settings.Data.AnnouncementsEnabled)
            {
                ClientWebSocket? socket = null;
                long connectedAt = 0;   // つながった時刻（0 はつながらなかった）
                try
                {
                    socket = new ClientWebSocket();
                    socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
                    socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);   // 返事が無ければ切れたとみなして、つなぎ直す
                    lock (Gate) _socket = socket;
                    SetStatus("接続中...");
                    using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        connectCts.CancelAfter(TimeSpan.FromSeconds(15));
                        await socket.ConnectAsync(WebSocketUri, connectCts.Token).ConfigureAwait(false);
                    }
                    SetStatus("接続中");
                    connectedAt = Environment.TickCount64;

                    try { await SyncNowAsync().ConfigureAwait(false); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                    catch (Exception ex) { Program.LogIgnored("AnnouncementService.InitialSync", ex); }

                    await ReceiveLoopAsync(socket, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
                {
                    // 相手側からの切断はふだんも起きる。下でつなぎ直すので、ログには残さない
                }
                catch (Exception ex)
                {
                    Program.LogIgnored("AnnouncementService.Connection", ex);
                }
                finally
                {
                    lock (Gate)
                    {
                        if (ReferenceEquals(_socket, socket)) _socket = null;
                    }
                    try { socket?.Dispose(); } catch (Exception ex) { Program.LogIgnored("AnnouncementService.DisposeSocket", ex); }
                }

                if (token.IsCancellationRequested || !App.Settings.Data.AnnouncementsEnabled) break;
                // 1分以上つながっていたときだけ、待ち時間を最初に戻す（すぐ切られる状態で、短い間隔の再接続を続けないため）
                if (connectedAt != 0 && Environment.TickCount64 - connectedAt >= 60_000) attempt = 0;
                SetStatus("再接続待ち");
                int[] retrySeconds = [3, 6, 12, 24, 48, 60];
                var seconds = retrySeconds[Math.Min(attempt, retrySeconds.Length - 1)];
                attempt = Math.Min(attempt + 1, retrySeconds.Length - 1);
                try { await Task.Delay(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            bool isCurrentRun;
            CancellationTokenSource? completedSource = null;
            lock (Gate)
            {
                isCurrentRun = _cts?.Token == token;
                if (isCurrentRun)
                {
                    _runner = null;
                    completedSource = _cts;
                    _cts = null;
                }
            }
            try { completedSource?.Dispose(); } catch (Exception ex) { Program.LogIgnored("AnnouncementService.DisposeCancellation", ex); }
            if (isCurrentRun)
                SetStatus(App.Settings.Data.AnnouncementsEnabled ? "切断" : "受信停止中");
        }
    }

    private static async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[8192];
        while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return;
                if (result.MessageType == WebSocketMessageType.Binary) continue;
                message.Write(buffer, 0, result.Count);
                if (message.Length > 64 * 1024)
                    throw new InvalidDataException("お知らせサーバーから受信したデータが大きすぎます。");
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Text && message.Length > 0)
                ProcessMessage(Encoding.UTF8.GetString(message.GetBuffer(), 0, checked((int)message.Length)));
        }
    }

    private static void ProcessMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("type", out var typeElement)) return;
            var type = typeElement.GetString();
            if (type == "announcement.created"
                && doc.RootElement.TryGetProperty("announcement", out var announcementElement))
            {
                var item = JsonSerializer.Deserialize<AnnouncementEntry>(announcementElement.GetRawText(), JsonOptions);
                if (item != null && AnnouncementStore.AddPush(item)) Notify(item);
            }
            else if (type == "announcement.deleted"
                && doc.RootElement.TryGetProperty("id", out var idElement))
            {
                var id = idElement.GetString();
                if (!string.IsNullOrWhiteSpace(id)) AnnouncementStore.Remove(id);
            }
            else if (type == "connected")
            {
                SetStatus("接続中");
            }
        }
        catch (Exception ex) { Program.LogIgnored("AnnouncementService.ProcessMessage", ex); }
    }

    private static void Notify(AnnouncementEntry item)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
            if (App.Settings.Data.AnnouncementToastOff) return;   // 一覧には残る（未読のまま）
            var body = item.Title;
            if (!string.IsNullOrWhiteSpace(item.Body)) body += "\n" + item.Body;
            WatchToast.Notify("NetCompassからのお知らせ", body, ("お知らせを見る", AnnouncementWindow.Open));
        }));
    }

    private static void SetStatus(string status)
    {
        bool changed;
        lock (Gate)
        {
            changed = _status != status;
            _status = status;
        }
        if (changed)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                dispatcher.BeginInvoke(new Action(() => StatusChanged?.Invoke()));
        }
    }
}
