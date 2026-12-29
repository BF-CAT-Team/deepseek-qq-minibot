using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bot.Core.Abstractions;
using Bot.Core.Config;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bot.Core.Llm;

/// <summary>
/// DeepSeek 图像理解客户端（OpenAI 兼容 /chat/completions 的多模态 content 块）。
/// <para>
/// 复用聊天配置里的 Base URL / API Key，但模型单独由 image_ds_model 指定（默认 deepseek-flash）。
/// 识别子调用强制关闭思考模式、低温度；图片以 base64 data URL 内联（平台临时 URL 不交给远端）。
/// 设置通过委托每次读取，所以配置页保存新 Key/Base URL 后无需重启。
/// </para>
/// </summary>
public sealed class DeepSeekVisionEngine : IVisionEngine, IDisposable
{
    private readonly Func<LlmSettings> _settings;
    private readonly ILogger<DeepSeekVisionEngine> _log;
    private readonly HttpClient _http;

    public DeepSeekVisionEngine(Func<LlmSettings> settings,
        ILogger<DeepSeekVisionEngine>? log = null,
        HttpClient? http = null)
    {
        _settings = settings;
        _log = log ?? NullLogger<DeepSeekVisionEngine>.Instance;
        _http = http ?? new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(60);
    }

    public string Name => "DeepSeek 识图";

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_settings().ApiKey);

    public string Status => IsAvailable
        ? "已配置 API Key（需模型支持图片输入）"
        : "未配置 API Key（在「连接」页填写并保存）";

    public async Task<VisionReadResult> DescribeAsync(VisionRequest request, CancellationToken cancellationToken)
    {
        if (request.ImageBytes is null || request.ImageBytes.Length == 0)
        {
            return VisionReadResult.Failed("图片为空");
        }

        var settings = _settings();
        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            return VisionReadResult.Failed("未配置 API Key");
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var baseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl)
                ? "https://api.deepseek.com"
                : settings.BaseUrl.TrimEnd('/');
            var url = baseUrl + "/chat/completions";

            var dataUrl = $"data:{request.ContentType};base64,{Convert.ToBase64String(request.ImageBytes)}";
            var body = new JsonObject
            {
                ["model"] = request.Model,
                ["messages"] = new JsonArray(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray(
                        new JsonObject { ["type"] = "text", ["text"] = request.Prompt },
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject
                            {
                                ["url"] = dataUrl,
                                ["detail"] = request.Detail,
                            },
                        }),
                }),
                ["max_tokens"] = request.MaxTokens,
                ["temperature"] = 0.2,
                ["stream"] = false,
            };

            // 与主聊天客户端同一口径：只对 deepseek 系模型发送思考模式开关。
            if (request.Model.StartsWith("deepseek", StringComparison.OrdinalIgnoreCase))
            {
                body["thinking"] = new JsonObject { ["type"] = "disabled" };
            }

            var json = body.ToJsonString();
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);

            using var response = await _http.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var latency = (int)stopwatch.ElapsedMilliseconds;

            if (response.IsSuccessStatusCode)
            {
                return ParseResponse(responseBody, latency);
            }

            var error = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "鉴权失败：请检查 API Key",
                HttpStatusCode.TooManyRequests => "限流（HTTP 429），请稍后再试",
                _ when (int)response.StatusCode >= 500 => $"服务端错误（HTTP {(int)response.StatusCode}）",
                _ => $"HTTP {(int)response.StatusCode}：{Truncate(responseBody, 200)}",
            };
            _log.LogWarning("DeepSeek 识图请求失败：{Error}", error);
            return VisionReadResult.Failed(error, latency);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return VisionReadResult.Failed("请求超时", (int)stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            return VisionReadResult.Failed(ex.Message, (int)stopwatch.ElapsedMilliseconds);
        }
    }

    private static VisionReadResult ParseResponse(string body, int latencyMs)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                return VisionReadResult.Failed("响应中没有 choices", latencyMs);
            }

            var message = choices[0].TryGetProperty("message", out var messageElement) ? messageElement : default;
            var content = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var contentElement)
                ? contentElement.GetString()
                : null;

            var promptTokens = 0;
            var completionTokens = 0;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                promptTokens = GetInt(usage, "prompt_tokens");
                completionTokens = GetInt(usage, "completion_tokens");
            }

            if (string.IsNullOrWhiteSpace(content))
            {
                return VisionReadResult.Failed("识图结果为空", latencyMs);
            }

            return VisionReadResult.Success(content.Trim(), promptTokens, completionTokens, latencyMs);
        }
        catch (JsonException ex)
        {
            return VisionReadResult.Failed("响应解析失败：" + ex.Message, latencyMs);
        }
    }

    private static int GetInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;

    private static string Truncate(string text, int limit) =>
        string.IsNullOrEmpty(text) || text.Length <= limit ? text : text[..limit] + "…";

    public void Dispose() => _http.Dispose();
}
