using Bot.Core.Abstractions;

namespace Bot.App;

/// <summary>
/// 不含 OCR 的精简版使用的占位引擎：界面与运行时都明确显示“当前版本不含 OCR”，
/// 不引用 Windows.Media.Ocr / WinRT 投影；选 ocr 模式时纯图会按没有图片处理并记录告警。
/// </summary>
internal sealed class UnavailableOcrEngine : IOcrEngine
{
    public const string Reason = "当前版本不含 OCR 功能（精简无 OCR 版）";

    public string Name => "未包含 OCR";

    public bool IsAvailable => false;

    public string Status => Reason;

    public Task<OcrReadResult> ReadTextAsync(byte[] imageBytes, CancellationToken cancellationToken) =>
        Task.FromResult(OcrReadResult.Failed(Reason));
}
