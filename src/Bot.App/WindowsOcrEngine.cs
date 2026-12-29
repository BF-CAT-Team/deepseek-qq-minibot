using Bot.Core.Abstractions;
using Bot.Core.Vision;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Bot.App;

/// <summary>
/// Windows 10/11 自带的 Windows.Media.Ocr。零额外进程/模型文件，但需要系统装有 OCR 语言包
/// （中文 Windows 通常自带 zh-Hans-CN）。不提供置信度，因此失败口径 A 只能拦下解码/识别异常、
/// 超时、空结果和纯标点噪音；认错的文字由提示词标注“可能有误”提示模型。
/// </summary>
internal sealed class WindowsOcrEngine : IOcrEngine
{
    /// <summary>解码前先限制像素数，防超大图/解压炸弹把内存拖垮（约 50MP，远高于常见截图）。</summary>
    private const ulong MaxPixels = 50_000_000;

    private readonly object _initGate = new();
    private readonly SemaphoreSlim _recognizeGate = new(1, 1);
    private bool _initialized;
    private OcrEngine? _engine;
    private bool _available;
    private string _status = "未检测";

    public string Name => "Windows.Media.Ocr";

    public bool IsAvailable
    {
        get
        {
            EnsureInitialized();
            return _available;
        }
    }

    public string Status
    {
        get
        {
            EnsureInitialized();
            return _status;
        }
    }

    private void EnsureInitialized()
    {
        lock (_initGate)
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            try
            {
                var languages = OcrEngine.AvailableRecognizerLanguages;
                Language? chosen = null;
                foreach (var language in languages)
                {
                    if (language.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = language;
                        break;
                    }
                }

                if (chosen is null)
                {
                    foreach (var language in languages)
                    {
                        if (language.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = language;
                            break;
                        }
                    }
                }

                chosen ??= languages.FirstOrDefault();
                if (chosen is null)
                {
                    _available = false;
                    _status = "不可用：系统未安装 OCR 语言包";
                    return;
                }

                _engine = OcrEngine.TryCreateFromLanguage(chosen);
                if (_engine is null)
                {
                    _available = false;
                    _status = $"不可用：无法创建 OCR 引擎（{chosen.LanguageTag}）";
                    return;
                }

                _available = true;
                _status = $"可用 · {chosen.LanguageTag}";
            }
            catch (Exception ex)
            {
                _available = false;
                _status = "不可用：" + Short(ex.Message);
            }
        }
    }

    public async Task<OcrReadResult> ReadTextAsync(byte[] imageBytes, CancellationToken cancellationToken)
    {
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return OcrReadResult.Failed("图片为空");
        }

        if (imageBytes.Length > ImageFetch.DefaultMaxBytes)
        {
            return OcrReadResult.Failed("图片过大");
        }

        EnsureInitialized();
        var engine = _engine;
        if (!_available || engine is null)
        {
            return OcrReadResult.Failed(_status);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(imageBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var width = decoder.PixelWidth;
            var height = decoder.PixelHeight;
            if (width == 0 || height == 0)
            {
                return OcrReadResult.Failed("无法解码图片");
            }

            if ((ulong)width * height > MaxPixels)
            {
                return OcrReadResult.Failed("图片像素过大");
            }

            // GIF/WebP 只取第 0 帧（BitmapDecoder 默认帧）：动图只看首帧，不逐帧识别。
            var maxDimension = (uint)OcrEngine.MaxImageDimension;
            SoftwareBitmap bitmap;
            if (width > maxDimension || height > maxDimension)
            {
                var scale = Math.Min((double)maxDimension / width, (double)maxDimension / height);
                var scaledWidth = Math.Max(1u, (uint)Math.Floor(width * scale));
                var scaledHeight = Math.Max(1u, (uint)Math.Floor(height * scale));
                var transform = new BitmapTransform
                {
                    ScaledWidth = scaledWidth,
                    ScaledHeight = scaledHeight,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                };
                bitmap = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Premultiplied,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage);
            }
            else
            {
                bitmap = await decoder.GetSoftwareBitmapAsync();
            }

            using (bitmap)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _recognizeGate.WaitAsync(cancellationToken);
                try
                {
                    var result = await engine.RecognizeAsync(bitmap);
                    return OcrReadResult.Success(result.Text);
                }
                finally
                {
                    _recognizeGate.Release();
                }
            }
        }
        catch (OperationCanceledException)
        {
            return OcrReadResult.Failed("超时或已取消");
        }
        catch (Exception ex)
        {
            return OcrReadResult.Failed("识别失败：" + Short(ex.Message));
        }
    }

    private static string Short(string? message) =>
        string.IsNullOrWhiteSpace(message) ? "未知错误" : message.Length <= 160 ? message : message[..160] + "…";
}
