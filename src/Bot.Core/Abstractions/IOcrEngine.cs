using Bot.Core.Domain;

namespace Bot.Core.Abstractions;

/// <summary>一次 OCR 的结果。失败与“识别为空”都按无文字处理，由运行时执行“当没收到图片”的口径。</summary>
public sealed record OcrReadResult(bool Ok, string? Text, string? Error)
{
    public static OcrReadResult Success(string? text) => new(true, text ?? string.Empty, null);

    public static OcrReadResult Failed(string error) => new(false, null, error);
}

/// <summary>
/// 本地 OCR 引擎（v1 是 Windows 自带的 Windows.Media.Ocr）。抽象出来是为了：
/// 1) 核心运行时可以在没有 Windows 投影的测试项目里用假引擎验证行为；
/// 2) 以后接入“视图小模型”时，图片理解入口可以沿用同一套异步/限时/失败降级流程。
/// </summary>
public interface IOcrEngine
{
    string Name { get; }

    /// <summary>是否可用。配置页与运行时都据此如实显示，不要在不可用时静默。</summary>
    bool IsAvailable { get; }

    /// <summary>一行可读状态，例如“可用 · zh-Hans-CN”或“不可用：未安装中文语言包”。</summary>
    string Status { get; }

    /// <summary>识别一张图片里的文字。失败时返回 Ok=false；空结果也可由调用方按无文字处理。</summary>
    Task<OcrReadResult> ReadTextAsync(byte[] imageBytes, CancellationToken cancellationToken);
}

/// <summary>
/// 适配器按自己的平台协议取回入站图片的原始字节。运行时在后台 OCR 任务里调用它，
/// 不要在 WebSocket 接收循环里同步等待 OCR。
/// </summary>
public interface IInboundImageSource
{
    Task<byte[]?> LoadImageAsync(IncomingImage image, CancellationToken cancellationToken);
}
