using System.Net;
using System.Net.Http;
using Bot.Core.Vision;
using Xunit;

namespace Bot.Tests;

/// <summary>入站图片 HTTP 读取：协议限制、大小闸门、鉴权头与状态码透传。</summary>
public sealed class ImageFetchTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        public HttpRequestMessage? LastRequest { get; private set; }

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(Respond(request));
        }
    }

    [Fact]
    public async Task Downloads_bytes_and_sends_optional_authorization_header()
    {
        using var handler = new StubHandler
        {
            Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 1, 2, 3 }),
            },
        };
        using var http = new HttpClient(handler);

        var result = await ImageFetch.TryGetAsync(http, "https://example.com/a.png", "QQBot test-token",
            CancellationToken.None);

        Assert.Equal(new byte[] { 1, 2, 3 }, result.Bytes);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("QQBot test-token", handler.LastRequest!.Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task Oversized_response_is_rejected()
    {
        using var handler = new StubHandler
        {
            Respond = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[10]),
            },
        };
        using var http = new HttpClient(handler);

        var result = await ImageFetch.TryGetAsync(http, "https://example.com/a.png", null, CancellationToken.None,
            maxBytes: 4);

        Assert.Null(result.Bytes);
        Assert.Equal("图片过大", result.Error);
    }

    [Fact]
    public async Task Auth_failure_status_is_preserved_for_caller_retry_logic()
    {
        using var handler = new StubHandler
        {
            Respond = _ => new HttpResponseMessage(HttpStatusCode.Forbidden),
        };
        using var http = new HttpClient(handler);

        var result = await ImageFetch.TryGetAsync(http, "https://example.com/a.png", null, CancellationToken.None);

        Assert.Null(result.Bytes);
        Assert.Equal(403, result.StatusCode);
    }

    [Fact]
    public async Task Non_http_scheme_is_rejected_without_any_request()
    {
        using var handler = new StubHandler();
        using var http = new HttpClient(handler);

        var result = await ImageFetch.TryGetAsync(http, "file:///C:/a.png", null, CancellationToken.None);

        Assert.Null(result.Bytes);
        Assert.Equal(0, handler.Calls);
    }
}
