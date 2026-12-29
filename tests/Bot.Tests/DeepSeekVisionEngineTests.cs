using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Bot.Core.Abstractions;
using Bot.Core.Config;
using Bot.Core.Llm;
using Xunit;

namespace Bot.Tests;

/// <summary>DeepSeek 多模态请求的报文形状、响应解析与错误映射（用桩 HTTP，不联网）。</summary>
public sealed class DeepSeekVisionEngineTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, string, HttpResponseMessage> Respond { get; set; } =
            (_, _) => new HttpResponseMessage(HttpStatusCode.OK);

        public List<(string Url, string? Auth, string Body)> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Requests)
            {
                Requests.Add((request.RequestUri?.ToString() ?? string.Empty, request.Headers.Authorization?.ToString(), body));
            }

            return Respond(request, body);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static DeepSeekVisionEngine Create(StubHandler handler, string apiKey = "test-key") =>
        new(() => new LlmSettings { BaseUrl = "https://api.deepseek.com", ApiKey = apiKey }, http: new HttpClient(handler));

    [Fact]
    public async Task Request_uses_openai_multimodal_content_blocks_and_disables_thinking()
    {
        var handler = new StubHandler
        {
            Respond = (_, _) => Json("""
                {"choices":[{"message":{"content":"一只橘猫躺在键盘上"}}],"usage":{"prompt_tokens":210,"completion_tokens":14}}
                """),
        };
        using var engine = Create(handler);
        var request = new VisionRequest(Harness.TestPng, "image/png", "deepseek-flash", "请概括图片", "low", 92);

        var result = await engine.DescribeAsync(request, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal("一只橘猫躺在键盘上", result.Text);
        Assert.Equal(210, result.PromptTokens);
        Assert.Equal(14, result.CompletionTokens);
        Assert.True(result.LatencyMs >= 0);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("https://api.deepseek.com/chat/completions", sent.Url);
        Assert.Equal("Bearer test-key", sent.Auth);
        var body = JsonNode.Parse(sent.Body)!.AsObject();
        Assert.Equal("deepseek-flash", body["model"]?.GetValue<string>());
        Assert.Equal(92, body["max_tokens"]?.GetValue<int>());
        Assert.Equal(0.2, body["temperature"]?.GetValue<double>());
        Assert.False(body["stream"]?.GetValue<bool>());
        Assert.Equal("disabled", body["thinking"]?["type"]?.GetValue<string>());
        Assert.Equal("disabled", body["thinking"]?["type"]?.GetValue<string>());

        var content = body["messages"]![0]!["content"]!.AsArray();
        Assert.Equal("text", content[0]!["type"]?.GetValue<string>());
        Assert.Equal("请概括图片", content[0]!["text"]?.GetValue<string>());
        Assert.Equal("image_url", content[1]!["type"]?.GetValue<string>());
        Assert.Equal("low", content[1]!["image_url"]!["detail"]?.GetValue<string>());
        Assert.StartsWith("data:image/png;base64,", content[1]!["image_url"]!["url"]?.GetValue<string>());
        Assert.EndsWith(Convert.ToBase64String(Harness.TestPng), content[1]!["image_url"]!["url"]?.GetValue<string>());
    }

    [Fact]
    public async Task Missing_api_key_fails_without_http_call()
    {
        var handler = new StubHandler();
        using var engine = Create(handler, apiKey: "");
        var request = new VisionRequest(Harness.TestPng, "image/png", "deepseek-flash", "请概括图片", "low", 92);

        var result = await engine.DescribeAsync(request, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("API Key", result.Error);
        Assert.False(engine.IsAvailable);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Unauthorized_response_maps_to_auth_error()
    {
        var handler = new StubHandler { Respond = (_, _) => Json("""{"error":"bad key"}""", HttpStatusCode.Unauthorized) };
        using var engine = Create(handler);

        var result = await engine.DescribeAsync(
            new VisionRequest(Harness.TestPng, "image/png", "deepseek-flash", "请概括图片", "low", 92),
            CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("鉴权失败", result.Error);
    }

    [Fact]
    public async Task Empty_content_or_bad_json_is_reported()
    {
        var handler = new StubHandler
        {
            Respond = (_, _) => Json("""{"choices":[{"message":{"content":""}}]}"""),
        };
        using var engine = Create(handler);

        var empty = await engine.DescribeAsync(
            new VisionRequest(Harness.TestPng, "image/png", "deepseek-flash", "请概括图片", "low", 92),
            CancellationToken.None);
        Assert.False(empty.Ok);
        Assert.Contains("为空", empty.Error);

        handler.Respond = (_, _) => Json("not json");
        var bad = await engine.DescribeAsync(
            new VisionRequest(Harness.TestPng, "image/png", "deepseek-flash", "请概括图片", "low", 92),
            CancellationToken.None);
        Assert.False(bad.Ok);
        Assert.Contains("解析失败", bad.Error);
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated()
    {
        var handler = new StubHandler
        {
            Respond = (_, _) => throw new OperationCanceledException(),
        };
        using var engine = Create(handler);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.DescribeAsync(
            new VisionRequest(Harness.TestPng, "image/png", "deepseek-flash", "请概括图片", "low", 92), cts.Token));
    }

    [Fact]
    public async Task Status_reflects_whether_api_key_is_configured()
    {
        var handler = new StubHandler();
        using var withKey = Create(handler);
        using var withoutKey = Create(handler, apiKey: "");
        var request = new VisionRequest(Harness.TestPng, "image/png", "deepseek-flash", "请概括图片", "low", 92);

        Assert.True(withKey.IsAvailable);
        Assert.Contains("API Key", withKey.Status);
        Assert.False(withoutKey.IsAvailable);
        Assert.Contains("未配置", withoutKey.Status);
        var result = await withoutKey.DescribeAsync(request, CancellationToken.None);
        Assert.False(result.Ok);
    }
}
