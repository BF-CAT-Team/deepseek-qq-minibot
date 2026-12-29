using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bot.Core.Abstractions;
using Bot.Core.Config;
using Bot.Core.Domain;
using Bot.SnowLuma;
using Xunit;

namespace Bot.Tests;

/// <summary>用本机回环的最小 OneBot WebSocket 服务验证真正握手、登录、收事件、动作回执，而不是只测 JSON 映射。</summary>
public sealed class SnowLumaWsTests
{
    private const string Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    [Fact]
    public async Task Connects_logs_in_receives_group_event_and_sends_with_echo_correlation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new TaskCompletionSource<IncomingMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sentAction = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = client.GetStream();
            var key = await ReadHandshakeKeyAsync(stream, timeout.Token);
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + Guid)));
            var response = Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
            await stream.WriteAsync(response, timeout.Token);
            using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));

            var login = await ReceiveJsonAsync(ws, timeout.Token);
            Assert.Equal("get_login_info", login["action"]!.GetValue<string>());
            await SendJsonAsync(ws, new JsonObject
            {
                ["status"] = "ok", ["retcode"] = 0, ["data"] = new JsonObject { ["user_id"] = 999 },
                ["echo"] = login["echo"]!.GetValue<string>(),
            }, timeout.Token);

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            await SendJsonAsync(ws, new JsonObject
            {
                ["post_type"] = "message", ["message_type"] = "group", ["group_id"] = 123456, ["user_id"] = 10001,
                ["message_id"] = 321, ["time"] = now,
                ["message"] = new JsonArray(
                    new JsonObject { ["type"] = "at", ["data"] = new JsonObject { ["qq"] = "999" } },
                    new JsonObject { ["type"] = "text", ["data"] = new JsonObject { ["text"] = "在吗" } }),
            }, timeout.Token);
            await SendJsonAsync(ws, new JsonObject
            {
                ["post_type"] = "message", ["message_type"] = "group", ["group_id"] = 123456, ["user_id"] = 10002,
                ["message_id"] = 322, ["time"] = now,
                ["message"] = new JsonArray(new JsonObject { ["type"] = "text", ["data"] = new JsonObject { ["text"] = "旁听" } }),
            }, timeout.Token);

            var send = await ReceiveJsonAsync(ws, timeout.Token);
            sentAction.TrySetResult(send);
            await SendJsonAsync(ws, new JsonObject
            {
                ["status"] = "ok", ["retcode"] = 0, ["data"] = new JsonObject { ["message_id"] = 555 },
                ["echo"] = send["echo"]!.GetValue<string>(),
            }, timeout.Token);
            await Task.Delay(300, timeout.Token);
        }, timeout.Token);

        await using var adapter = new SnowLumaAdapter(
            new SnowLumaSettings { WsUrl = $"ws://127.0.0.1:{port}/", AccessToken = "test-token" },
            options: new SnowLumaClientOptions
            {
                ActionTimeout = TimeSpan.FromSeconds(3),
                HeartbeatInterval = TimeSpan.Zero,
                Reconnect = false,
            });
        adapter.MessageReceived += message =>
        {
            received.TrySetResult(message);
            return Task.CompletedTask;
        };
        await adapter.StartAsync(timeout.Token);
        for (var i = 0; i < 80 && !adapter.Status.Online; i++)
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.True(adapter.Status.Online, adapter.Status.Summary);
        var incoming = await received.Task.WaitAsync(timeout.Token);
        Assert.Equal("123456", incoming.ChatId);
        Assert.Equal("在吗", incoming.Content);
        Assert.True(incoming.MentionsBot);
        for (var i = 0; i < 40 && adapter.Status.InboundCount < 2; i++)
        {
            await Task.Delay(25, timeout.Token);
        }
        Assert.Equal(2, adapter.Status.InboundCount);
        Assert.True(adapter.Status.ReceivesAllGroupMessages); // 收到非 @ 的普通群消息，才证明可以旁听全群。

        await adapter.SendAsync(new OutgoingMessage("123456", ChatKind.Group, "你好", MentionOpenId: "10001", ReplyToMessageId: "321"), timeout.Token);
        var action = await sentAction.Task.WaitAsync(timeout.Token);
        Assert.Equal("send_group_msg", action["action"]!.GetValue<string>());
        Assert.Equal(123456L, action["params"]!["group_id"]!.GetValue<long>());
        var segments = action["params"]!["message"]!.AsArray();
        Assert.Equal("reply", segments[0]!["type"]!.GetValue<string>());
        Assert.Equal("at", segments[1]!["type"]!.GetValue<string>());
        Assert.Equal("10001", segments[1]!["data"]!["qq"]!.GetValue<string>());
        Assert.Equal("text", segments[2]!["type"]!.GetValue<string>());
        Assert.Equal("你好", segments[2]!["data"]!["text"]!.GetValue<string>());
        Assert.Equal(1, adapter.Status.OutboundCount);
        Assert.NotNull(adapter.Status.LastOutboundAt);

        try { await server.WaitAsync(timeout.Token); } catch (OperationCanceledException) { }
        listener.Stop();
    }

    [Fact]
    public async Task LoadImageAsync_falls_back_to_get_image_action()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var imageBytes = new byte[] { 9, 8, 7, 6 };
        var actionName = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = client.GetStream();
            var key = await ReadHandshakeKeyAsync(stream, timeout.Token);
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + Guid)));
            var response = Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
            await stream.WriteAsync(response, timeout.Token);
            using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));

            var login = await ReceiveJsonAsync(ws, timeout.Token);
            Assert.Equal("get_login_info", login["action"]!.GetValue<string>());
            await SendJsonAsync(ws, new JsonObject
            {
                ["status"] = "ok", ["retcode"] = 0, ["data"] = new JsonObject { ["user_id"] = 999 },
                ["echo"] = login["echo"]!.GetValue<string>(),
            }, timeout.Token);

            var action = await ReceiveJsonAsync(ws, timeout.Token);
            actionName.TrySetResult(action["action"]!.GetValue<string>());
            await SendJsonAsync(ws, new JsonObject
            {
                ["status"] = "ok", ["retcode"] = 0,
                ["data"] = new JsonObject { ["base64"] = Convert.ToBase64String(imageBytes) },
                ["echo"] = action["echo"]!.GetValue<string>(),
            }, timeout.Token);
            await Task.Delay(200, timeout.Token);
        }, timeout.Token);

        await using var adapter = new SnowLumaAdapter(
            new SnowLumaSettings { WsUrl = $"ws://127.0.0.1:{port}/", AccessToken = "test-token" },
            options: new SnowLumaClientOptions
            {
                ActionTimeout = TimeSpan.FromSeconds(3),
                HeartbeatInterval = TimeSpan.Zero,
                Reconnect = false,
            });
        await adapter.StartAsync(timeout.Token);
        for (var i = 0; i < 80 && !adapter.Status.Online; i++)
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.True(adapter.Status.Online, adapter.Status.Summary);
        var bytes = await adapter.LoadImageAsync(new IncomingImage { File = "abc.png" }, timeout.Token);

        Assert.Equal(imageBytes, bytes);
        Assert.Equal("get_image", await actionName.Task.WaitAsync(timeout.Token));
        try { await server.WaitAsync(timeout.Token); } catch (OperationCanceledException) { }
        listener.Stop();
    }

    private static async Task<string> ReadHandshakeKeyAsync(NetworkStream stream, CancellationToken token)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < 32 * 1024)
        {
            var n = await stream.ReadAsync(one, token);
            if (n == 0) throw new IOException("连接在握手前关闭");
            bytes.Add(one[0]);
            var len = bytes.Count;
            if (len >= 4 && bytes[len - 4] == 13 && bytes[len - 3] == 10 && bytes[len - 2] == 13 && bytes[len - 1] == 10)
            {
                break;
            }
        }

        var text = Encoding.ASCII.GetString(bytes.ToArray());
        foreach (var line in text.Split("\r\n"))
        {
            if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
            {
                return line[(line.IndexOf(':') + 1)..].Trim();
            }
        }

        throw new InvalidDataException("缺少 Sec-WebSocket-Key");
    }

    private static async Task<JsonObject> ReceiveJsonAsync(WebSocket ws, CancellationToken token)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, token);
            if (result.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException();
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) break;
        }

        return JsonNode.Parse(ms.ToArray())!.AsObject();
    }

    private static Task SendJsonAsync(WebSocket ws, JsonObject payload, CancellationToken token) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(payload.ToJsonString()), WebSocketMessageType.Text, true, token);
}
