using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bot.Core.Abstractions;
using Bot.Core.Config;
using Bot.Core.Domain;
using Bot.Core.Vision;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bot.SnowLuma;

public sealed class SnowLumaClientOptions
{
    public TimeSpan ActionTimeout { get; init; } = TimeSpan.FromSeconds(12);
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan MinReconnectDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);
    public bool Reconnect { get; init; } = true;
}

/// <summary>SnowLuma OneBot v11 WebSocket 客户端：主动连接、只收发群消息、真实状态与动作关联。</summary>
public sealed class SnowLumaAdapter : IChatAdapter, IInboundImageSource
{
    private sealed class PendingAction
    {
        public PendingAction(string action)
        {
            Action = action;
            Completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public string Action { get; }
        public TaskCompletionSource<JsonElement> Completion { get; }
    }

    private readonly SnowLumaSettings _settings;
    private readonly SnowLumaClientOptions _options;
    private readonly ILogger<SnowLumaAdapter> _log;
    private readonly Uri? _uri;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, PendingAction> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _knownGroups = new(StringComparer.Ordinal);
    private readonly object _statusLock = new();
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private Task? _run;
    private ClientWebSocket? _socket;
    private HttpClient? _imageHttp;
    private string _state = "stopped";
    private string _summary = "未启动";
    private string _lastError = string.Empty;
    private DateTimeOffset _since = DateTimeOffset.Now;
    private DateTimeOffset? _lastIn;
    private DateTimeOffset? _lastOut;
    private DateTimeOffset? _lastHeartbeat;
    private long _inbound;
    private long _outbound;
    private int _reconnects;
    private volatile string _selfId = string.Empty;
    private volatile bool _receivesAll;

    public SnowLumaAdapter(SnowLumaSettings settings, ILogger<SnowLumaAdapter>? log = null, SnowLumaClientOptions? options = null)
    {
        _settings = settings;
        _options = options ?? new SnowLumaClientOptions();
        _log = log ?? NullLogger<SnowLumaAdapter>.Instance;
        if (Uri.TryCreate(settings.WsUrl?.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == "ws" || uri.Scheme == "wss"))
        {
            _uri = uri;
        }
    }

    public string Name => "snowluma";

    public AdapterCapabilities Capabilities => new(_receivesAll, SupportsDirectMessage: false);

    public event Func<IncomingMessage, Task>? MessageReceived;

    public AdapterStatus Status
    {
        get
        {
            lock (_statusLock)
            {
                return new AdapterStatus
                {
                    Name = Name,
                    Online = _state == "online",
                    State = _state,
                    Summary = _summary,
                    Since = _since,
                    LastInboundAt = _lastIn,
                    LastOutboundAt = _lastOut,
                    InboundCount = Interlocked.Read(ref _inbound),
                    OutboundCount = Interlocked.Read(ref _outbound),
                    Reconnects = _reconnects,
                    LastError = string.IsNullOrWhiteSpace(_lastError) ? null : _lastError,
                    LastHeartbeatAt = _lastHeartbeat,
                    ReceivesAllGroupMessages = _receivesAll,
                    GatewayUrl = SafeUri(),
                    Detail = _selfId.Length > 0 ? "仅群聊；连接动作由本机主动发起" : "仅群聊",
                };
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_run is not null)
        {
            return Task.CompletedTask;
        }

        if (_uri is null)
        {
            SetError("SnowLuma 地址无效：需要 ws:// 或 wss:// 地址");
            return Task.CompletedTask;
        }

        SetState("connecting", "正在连接 SnowLuma…");
        _run = RunSupervisedAsync(_cts.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 运行时后台 OCR 任务调用：按 OneBot image 段的 file/url 取图；必要时回退到 <c>get_image</c> 动作。
    /// 取不到就返回 null，由运行时按“没有图片”处理。
    /// </summary>
    public async Task<byte[]?> LoadImageAsync(IncomingImage image, CancellationToken cancellationToken)
    {
        if (image is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var file = image.File?.Trim();
            if (!string.IsNullOrWhiteSpace(file))
            {
                if (file.StartsWith("base64://", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = ImageFetch.TryDecodeBase64(file, ImageFetch.DefaultMaxBytes);
                    if (bytes is not null)
                    {
                        return bytes;
                    }
                }
                else if (file.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                         && Uri.TryCreate(file, UriKind.Absolute, out var fileUri))
                {
                    var bytes = await ImageFetch.ReadLocalFileAsync(fileUri.LocalPath, cancellationToken)
                        .ConfigureAwait(false);
                    if (bytes is not null)
                    {
                        return bytes;
                    }
                }
                else if (Path.IsPathFullyQualified(file))
                {
                    var bytes = await ImageFetch.ReadLocalFileAsync(file, cancellationToken).ConfigureAwait(false);
                    if (bytes is not null)
                    {
                        return bytes;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(image.Url))
            {
                var fetched = await ImageFetch.TryGetAsync(ImageHttp, image.Url, null, cancellationToken)
                    .ConfigureAwait(false);
                if (fetched.Bytes is not null)
                {
                    return fetched.Bytes;
                }
            }

            if (!string.IsNullOrWhiteSpace(file)
                && string.Equals(Status.State, "online", StringComparison.Ordinal))
            {
                var response = await RequestActionAsync("get_image",
                    new JsonObject { ["file"] = file }, _options.ActionTimeout, cancellationToken,
                    requireOnline: true).ConfigureAwait(false);
                EnsureSuccess(response, "get_image");
                var bytes = await ReadGetImageResultAsync(response, cancellationToken).ConfigureAwait(false);
                if (bytes is not null)
                {
                    return bytes;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning("SnowLuma 图片读取失败：{Error}", Clip(ex.Message));
        }

        return null;
    }

    private HttpClient ImageHttp => _imageHttp ??= new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

    private async Task<byte[]?> ReadGetImageResultAsync(JsonElement response, CancellationToken cancellationToken)
    {
        if (!response.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (data.TryGetProperty("base64", out var b64) && b64.ValueKind == JsonValueKind.String)
        {
            var bytes = ImageFetch.TryDecodeBase64(b64.GetString(), ImageFetch.DefaultMaxBytes);
            if (bytes is not null)
            {
                return bytes;
            }
        }

        if (data.TryGetProperty("file", out var fileEl) && fileEl.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(fileEl.GetString()))
        {
            var path = fileEl.GetString()!;
            if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(path, UriKind.Absolute, out var uri))
            {
                path = uri.LocalPath;
            }

            var bytes = await ImageFetch.ReadLocalFileAsync(path, cancellationToken).ConfigureAwait(false);
            if (bytes is not null)
            {
                return bytes;
            }
        }

        if (data.TryGetProperty("url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(urlEl.GetString()))
        {
            var fetched = await ImageFetch.TryGetAsync(ImageHttp, urlEl.GetString(), null, cancellationToken)
                .ConfigureAwait(false);
            if (fetched.Bytes is not null)
            {
                return fetched.Bytes;
            }
        }

        return null;
    }

    public async Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        if (message.Kind != ChatKind.Group || string.IsNullOrWhiteSpace(message.ChatId) || !message.ChatId.All(char.IsAsciiDigit))
        {
            throw new NotSupportedException("SnowLuma 适配器首版只支持发送群消息");
        }

        if (!long.TryParse(message.ChatId, out var groupId))
        {
            throw new ArgumentException("群号格式无效");
        }

        if (!_knownGroups.ContainsKey(message.ChatId))
        {
            throw new InvalidOperationException("拒绝向尚未作为群消息来源出现的群发送");
        }

        string? image = null;
        if (message.Sticker is { } sticker)
        {
            var bytes = await File.ReadAllBytesAsync(sticker.FilePath, cancellationToken).ConfigureAwait(false);
            image = Convert.ToBase64String(bytes);
        }

        var segments = OneBotMessageMapper.BuildSegments(message, image);
        if (segments.Count == 0 || (image is null && string.IsNullOrEmpty(message.Content)))
        {
            throw new ArgumentException("没有可发送的正文或表情包");
        }

        var parameters = new JsonObject
        {
            ["group_id"] = groupId,
            ["message"] = segments,
        };
        var response = await RequestActionAsync("send_group_msg", parameters, _options.ActionTimeout, cancellationToken, requireOnline: true)
            .ConfigureAwait(false);
        EnsureSuccess(response, "send_group_msg");
        var now = DateTimeOffset.Now;
        lock (_statusLock)
        {
            _lastOut = now;
            _lastError = string.Empty;
        }

        Interlocked.Increment(ref _outbound);
    }

    private string SafeUri()
    {
        if (_uri is null)
        {
            return string.Empty;
        }

        return _uri.GetLeftPart(UriPartial.Path);
    }

    private void SetState(string state, string summary)
    {
        lock (_statusLock)
        {
            if (_state != state)
            {
                _since = DateTimeOffset.Now;
            }

            _state = state;
            _summary = summary;
        }
    }

    private void SetError(string error)
    {
        lock (_statusLock)
        {
            _lastError = Clip(error);
            _state = "error";
            _summary = Clip(error);
            _since = DateTimeOffset.Now;
        }
    }

    private static string Clip(string text) => string.IsNullOrEmpty(text) ? "未知错误" : text.Length <= 240 ? text : text[..240] + "…";

    private async Task RunSupervisedAsync(CancellationToken token)
    {
        var attempt = 0;
        while (!token.IsCancellationRequested)
        {
            if (attempt > 0)
            {
                Interlocked.Increment(ref _reconnects);
                SetState("reconnecting", $"SnowLuma 未连接，正在第 {attempt + 1} 次尝试自动重连");
            }

            try
            {
                await RunConnectionAsync(token).ConfigureAwait(false);
                attempt = 0;
                if (!_options.Reconnect)
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                attempt++;
                lock (_statusLock)
                {
                    _lastError = Clip(ex.Message);
                }

                _log.LogWarning("SnowLuma 连接中断：{Error}", Clip(ex.Message));
                if (!_options.Reconnect)
                {
                    SetState("error", "SnowLuma 连接失败：" + Clip(ex.Message));
                    break;
                }
            }

            var seconds = Math.Min(_options.MaxReconnectDelay.TotalSeconds,
                _options.MinReconnectDelay.TotalSeconds * Math.Pow(2, Math.Min(5, attempt)));
            var jitter = 0.8 + Random.Shared.NextDouble() * 0.4;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds * jitter), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
        }

        SetState("stopped", "SnowLuma 已停止");
    }

    private async Task RunConnectionAsync(CancellationToken token)
    {
        Task? heartbeat = null;
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        if (!string.IsNullOrWhiteSpace(_settings.AccessToken))
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + _settings.AccessToken);
        }

        using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            SetState("connecting", "正在连接 SnowLuma…");
            await socket.ConnectAsync(_uri!, connection.Token).ConfigureAwait(false);
            _socket = socket;
            SetState("connecting", "SnowLuma WebSocket 已连接，正在取得登录信息…");
            var loginReady = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var receive = ReceiveLoopAsync(socket, loginReady.Task, connection.Token);
            var info = await RequestActionAsync("get_login_info", null, _options.ActionTimeout, connection.Token, requireOnline: false)
                .ConfigureAwait(false);
            EnsureSuccess(info, "get_login_info");
            if (!info.TryGetProperty("data", out var data)
                || !data.TryGetProperty("user_id", out var selfRaw)
                || OneBotMessageMapper.CanonicalDigits(selfRaw) is not { } self)
            {
                throw new InvalidOperationException("get_login_info 没有返回有效的机器人 QQ 号");
            }

            _selfId = self;
            loginReady.TrySetResult(self);
            lock (_statusLock)
            {
                _lastError = string.Empty;
                _state = "online";
                _summary = "SnowLuma 已连接（仅群聊）";
                _since = DateTimeOffset.Now;
                _lastHeartbeat = DateTimeOffset.Now;
            }

            _log.LogInformation("SnowLuma 已连接并就绪");
            heartbeat = HeartbeatLoopAsync(socket, connection.Token);
            await receive.ConfigureAwait(false);
            connection.Cancel();
            await IgnoreCancel(heartbeat).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (WebSocketException ex)
        {
            throw new InvalidOperationException("SnowLuma WebSocket 连接失败：" + ex.Message, ex);
        }
        finally
        {
            connection.Cancel();
            if (heartbeat is not null)
            {
                await IgnoreCancel(heartbeat).ConfigureAwait(false);
            }
            _socket = null;
            _selfId = string.Empty;
            _receivesAll = false;
            FailPending(new IOException("SnowLuma 连接已断开"));
            if (!token.IsCancellationRequested)
            {
                SetState("reconnecting", "SnowLuma 连接已断开，准备重连");
            }
        }
    }

    private static async Task IgnoreCancel(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, Task<string> loginReady, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        using var frame = new MemoryStream();
        while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            frame.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new WebSocketException("SnowLuma 关闭了 WebSocket 连接");
                }

                frame.Write(buffer, 0, result.Count);
                if (frame.Length > 4 * 1024 * 1024)
                {
                    throw new InvalidOperationException("SnowLuma 单帧消息过大");
                }
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text)
            {
                continue;
            }

            using var doc = JsonDocument.Parse(frame.ToArray());
            var root = doc.RootElement.Clone();
            if (root.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (root.TryGetProperty("echo", out var echo)
                && echo.ValueKind == JsonValueKind.String
                && _pending.TryGetValue(echo.GetString()!, out var pending))
            {
                if (_pending.TryRemove(echo.GetString()!, out pending))
                {
                    pending.Completion.TrySetResult(root);
                }
                continue;
            }

            if (root.TryGetProperty("post_type", out var post) && post.ValueKind == JsonValueKind.String
                && post.GetString() == "meta_event")
            {
                lock (_statusLock)
                {
                    _lastHeartbeat = DateTimeOffset.Now;
                }
                continue;
            }

            // 登录响应到达和随后的事件可能在同一批帧里；事件要等 selfId 确定后再转换，
            // 否则 @机器人 会被误当 @别人，自己的回显也过滤不掉。
            var self = await loginReady.WaitAsync(token).ConfigureAwait(false);
            await DispatchEventAsync(root, self, token).ConfigureAwait(false);
        }
    }

    private async Task DispatchEventAsync(JsonElement evt, string selfId, CancellationToken token)
    {
        var now = DateTimeOffset.Now;
        var incoming = OneBotMessageMapper.CreateIncoming(
            evt, selfId, now, TimeSpan.FromSeconds(Math.Max(0, _settings.MaxEventAgeSeconds)), out var ignored);
        if (incoming is null)
        {
            var postType = evt.TryGetProperty("post_type", out var pt) ? pt.GetString() : null;
            if (postType is "message" or "message_sent")
            {
                _log.LogDebug("SnowLuma 丢弃事件：{Reason}", ignored);
            }
            return;
        }

        if (!string.IsNullOrEmpty(incoming.MessageId))
        {
            var key = incoming.ChatId + "\u001F" + incoming.MessageId;
            lock (_seen)
            {
                var cutoff = now.AddMinutes(-15);
                foreach (var old in _seen.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToArray())
                {
                    _seen.Remove(old);
                }

                if (!_seen.TryAdd(key, now))
                {
                    return;
                }

                if (_seen.Count > 20_000)
                {
                    _seen.Clear();
                    _seen[key] = now;
                }
            }
        }

        if (!incoming.MentionsBot)
        {
            _receivesAll = true;
        }

        _knownGroups[incoming.ChatId] = 0;
        lock (_statusLock)
        {
            _lastIn = now;
            _lastHeartbeat = now;
        }
        Interlocked.Increment(ref _inbound);

        var handler = MessageReceived;
        if (handler is null)
        {
            return;
        }

        try
        {
            await handler(incoming).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning("SnowLuma 入站处理失败：{Error}", Clip(ex.Message));
        }
    }

    private async Task HeartbeatLoopAsync(ClientWebSocket socket, CancellationToken token)
    {
        if (_options.HeartbeatInterval <= TimeSpan.Zero)
        {
            return;
        }

        while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            await Task.Delay(_options.HeartbeatInterval, token).ConfigureAwait(false);
            try
            {
                _ = await RequestActionAsync("get_status", null, _options.HeartbeatTimeout, token, requireOnline: true)
                    .ConfigureAwait(false);
                // 收到与本次 echo 匹配的响应就说明链路仍通；协议端不支持 get_status 时返回失败响应也不算掉线。
                lock (_statusLock)
                {
                    _lastHeartbeat = DateTimeOffset.Now;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning("SnowLuma 保活没有响应，主动断开重连：{Error}", Clip(ex.Message));
                socket.Abort();
                return;
            }
        }
    }

    private async Task<JsonElement> RequestActionAsync(string action, JsonObject? parameters, TimeSpan timeout,
        CancellationToken cancellationToken, bool requireOnline)
    {
        if (requireOnline && !string.Equals(Status.State, "online", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SnowLuma 当前不在线");
        }

        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open)
        {
            throw new InvalidOperationException("SnowLuma WebSocket 尚未连接");
        }

        var echo = Guid.NewGuid().ToString("N");
        var pending = new PendingAction(action);
        if (!_pending.TryAdd(echo, pending))
        {
            throw new InvalidOperationException("无法登记 SnowLuma 动作请求");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            var payload = new JsonObject
            {
                ["action"] = action,
                ["params"] = parameters ?? new JsonObject(),
                ["echo"] = echo,
            };
            var bytes = Encoding.UTF8.GetBytes(payload.ToJsonString());
            await _sendLock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            try
            {
                if (socket.State != WebSocketState.Open)
                {
                    throw new InvalidOperationException("SnowLuma WebSocket 已断开");
                }

                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, timeoutCts.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }

            return await pending.Completion.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"SnowLuma 动作 {action} 超时");
        }
        finally
        {
            _pending.TryRemove(echo, out _);
        }
    }

    private void FailPending(Exception error)
    {
        foreach (var key in _pending.Keys.ToArray())
        {
            if (_pending.TryRemove(key, out var pending))
            {
                pending.Completion.TrySetException(error);
            }
        }
    }

    private static void EnsureSuccess(JsonElement response, string action)
    {
        var retcode = response.TryGetProperty("retcode", out var rc) && rc.ValueKind == JsonValueKind.Number && rc.TryGetInt32(out var code)
            ? code
            : -1;
        var status = response.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() : string.Empty;
        if (retcode == 0 && status is "ok" or "async")
        {
            return;
        }

        var message = response.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String ? msg.GetString()
            : response.TryGetProperty("wording", out var word) && word.ValueKind == JsonValueKind.String ? word.GetString() : null;
        throw new InvalidOperationException($"SnowLuma {action} 失败（status={status}, retcode={retcode}）：{Clip(message ?? "协议端拒绝")}");
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            _socket?.Abort();
        }
        catch
        {
            // 已释放的连接
        }

        if (_run is not null)
        {
            try
            {
                await _run.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 关闭时不再抛
            }
        }

        FailPending(new ObjectDisposedException(nameof(SnowLumaAdapter)));
        _imageHttp?.Dispose();
        _imageHttp = null;
        _cts.Dispose();
        _sendLock.Dispose();
    }
}
