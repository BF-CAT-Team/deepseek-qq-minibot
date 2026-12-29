using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bot.Core.Config;

namespace Bot.Core.Search;

/// <summary>Search API 的一条网页结果，只保留做摘要/展示需要的字段。</summary>
public sealed record WebSearchItem(
    string Title,
    string Url,
    string SiteName,
    string Snippet,
    string Summary,
    string? PublishedAt,
    int Authority,
    double RerankScore);

public sealed record WebSearchResponse(
    bool Ok,
    IReadOnlyList<WebSearchItem> Items,
    int LatencyMs,
    string? ErrorCode = null,
    string? ErrorMessage = null)
{
    public static WebSearchResponse Fail(string code, string message, int latencyMs = 0) =>
        new(false, Array.Empty<WebSearchItem>(), latencyMs, code, message);
}

public interface IWebSearchClient
{
    Task<WebSearchResponse> SearchAsync(string query, int count, CancellationToken cancellationToken);
}

/// <summary>
/// DeepSeek 官方 Search API 客户端（POST /v1/tools/search）。
/// 与聊天共用 API Key；这里只取结构化结果，不抓网页正文。
/// </summary>
public sealed class DeepSeekWebSearchClient : IWebSearchClient, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(8);

    private readonly HttpClient _http;
    private readonly LlmSettings _settings;

    public DeepSeekWebSearchClient(LlmSettings settings, HttpClient? http = null)
    {
        _settings = settings;
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<WebSearchResponse> SearchAsync(string query, int count, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_settings.ApiKey))
        {
            return WebSearchResponse.Fail("E_SEARCH_CONFIG", "未配置 API Key");
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var payload = new SearchPayload
            {
                Query = query,
                Count = Math.Clamp(count, 1, 10),
                NeedContent = false,
            };
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            using var request = new HttpRequestMessage(HttpMethod.Post, BuildUri())
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SearchTimeout);
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode switch
                {
                    401 or 403 => "E_SEARCH_AUTH",
                    402 => "E_SEARCH_BALANCE",
                    429 => "E_SEARCH_RATE",
                    >= 500 => "E_SEARCH_SERVER",
                    _ => "E_SEARCH_HTTP",
                };
                return WebSearchResponse.Fail(code,
                    $"HTTP {(int)response.StatusCode}: {ExtractError(body)}", (int)stopwatch.ElapsedMilliseconds);
            }

            return ParseResponse(body, (int)stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return WebSearchResponse.Fail("E_SEARCH_TIMEOUT", "搜索超时", (int)stopwatch.ElapsedMilliseconds);
        }
        catch (HttpRequestException ex)
        {
            return WebSearchResponse.Fail("E_SEARCH_NETWORK", ex.Message, (int)stopwatch.ElapsedMilliseconds);
        }
    }

    private Uri BuildUri()
    {
        var baseUrl = string.IsNullOrWhiteSpace(_settings.BaseUrl)
            ? "https://api.deepseek.com"
            : _settings.BaseUrl.TrimEnd('/');
        var path = baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? "/tools/search"
            : "/v1/tools/search";
        return new Uri(baseUrl + path);
    }

    private static WebSearchResponse ParseResponse(string body, int latencyMs)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return WebSearchResponse.Fail("E_SEARCH_PARSE", "响应中没有 results", latencyMs);
            }

            var items = new List<WebSearchItem>();
            foreach (var item in results.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var title = GetString(item, "title");
                var url = GetString(item, "url");
                var snippet = GetString(item, "snippet");
                var summary = GetString(item, "summary");
                if (title.Length == 0 && snippet.Length == 0 && summary.Length == 0)
                {
                    continue;
                }

                items.Add(new WebSearchItem(
                    title,
                    url,
                    GetString(item, "site_name"),
                    snippet.Length > 0 ? snippet : summary,
                    summary,
                    GetStringOrNull(item, "date"),
                    GetInt(item, "authority"),
                    GetDouble(item, "rerank_score")));
            }

            return new WebSearchResponse(true, items, latencyMs);
        }
        catch (JsonException ex)
        {
            return WebSearchResponse.Fail("E_SEARCH_PARSE", "响应解析失败：" + ex.Message, latencyMs);
        }
    }

    private static string ExtractError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error)
                && error.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                return message.GetString() ?? "未知错误";
            }
        }
        catch (JsonException)
        {
        }

        return body.Length <= 200 ? body : body[..200] + "…";
    }

    private static string GetString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string? GetStringOrNull(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int GetInt(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : -1;

    private static double GetDouble(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : 0;

    public void Dispose() => _http.Dispose();

    private sealed class SearchPayload
    {
        public string Query { get; set; } = string.Empty;

        public int Count { get; set; }

        public bool NeedContent { get; set; }
    }
}

/// <summary>按 Base URL / API Key 缓存搜索客户端，配置改了热生效，与 ModelProvider 同一思路。</summary>
public sealed class WebSearchProvider : IDisposable
{
    private readonly Func<LlmSettings, IWebSearchClient> _factory;
    private readonly object _gate = new();
    private (string BaseUrl, string Key, IWebSearchClient Client)? _cached;

    public WebSearchProvider(Func<LlmSettings, IWebSearchClient>? factory = null)
    {
        _factory = factory ?? (settings => new DeepSeekWebSearchClient(settings));
    }

    public IWebSearchClient Get(LlmSettings settings)
    {
        lock (_gate)
        {
            if (_cached is { } cached
                && cached.BaseUrl == settings.BaseUrl
                && cached.Key == settings.ApiKey)
            {
                return cached.Client;
            }

            (_cached?.Client as IDisposable)?.Dispose();
            var client = _factory(settings);
            _cached = (settings.BaseUrl, settings.ApiKey, client);
            return client;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            (_cached?.Client as IDisposable)?.Dispose();
            _cached = null;
        }
    }
}
