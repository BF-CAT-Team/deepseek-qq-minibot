namespace Bot.Core.Abstractions;

/// <summary>一次识图调用的输入。图片是下载后的原始字节（data URL 由引擎自己拼），文件名/平台 URL 不可信。</summary>
public sealed record VisionRequest(
    byte[] ImageBytes,
    string ContentType,
    string Model,
    string Prompt,
    string Detail,
    int MaxTokens);

/// <summary>一次识图调用的结果。失败与“识别为空”都由调用方按没有图片处理。</summary>
public sealed record VisionReadResult(
    bool Ok,
    string? Text,
    string? Error,
    int PromptTokens = 0,
    int CompletionTokens = 0,
    int LatencyMs = 0)
{
    public static VisionReadResult Success(string? text, int promptTokens = 0, int completionTokens = 0, int latencyMs = 0) =>
        new(true, text ?? string.Empty, null, promptTokens, completionTokens, latencyMs);

    public static VisionReadResult Failed(string error, int latencyMs = 0) =>
        new(false, null, error, 0, 0, latencyMs);
}

/// <summary>
/// 远端图片理解引擎（v1 是 DeepSeek `deepseek-flash` 的图像理解）。
/// 抽象出来是为了：运行时可以在测试里用假引擎验证缓存、超时、降级；
/// 以后换模型/换供应商时，运行时与缓存层不需要改。
/// </summary>
public interface IVisionEngine
{
    string Name { get; }

    /// <summary>是否已配置可用（例如 API Key 已填）。配置页与运行时都如实显示。</summary>
    bool IsAvailable { get; }

    /// <summary>一行可读状态，例如“已配置 API Key ... ”或“未配置 API Key”。</summary>
    string Status { get; }

    /// <summary>识图一张图片。失败返回 Ok=false；调用方按没有图片处理。</summary>
    Task<VisionReadResult> DescribeAsync(VisionRequest request, CancellationToken cancellationToken);
}
