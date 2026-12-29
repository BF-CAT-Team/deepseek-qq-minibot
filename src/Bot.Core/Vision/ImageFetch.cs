using System.Net.Http;

namespace Bot.Core.Vision;

/// <summary>
/// 入站图片字节读取。所有入口统一限制协议与大小，避免一张异常图片拖垮进程内存。
/// 网络超时由调用方的 CancellationToken 控制，不在这里写死。
/// </summary>
public static class ImageFetch
{
    public const int DefaultMaxBytes = 10 * 1024 * 1024;

    public sealed record HttpResult(int StatusCode, byte[]? Bytes, string? Error);

    /// <summary>读取 http/https 图片；非 2xx 时保留状态码，便于 QQ 侧决定是否带鉴权头重试。</summary>
    public static async Task<HttpResult> TryGetAsync(
        HttpClient http,
        string? url,
        string? authorization,
        CancellationToken cancellationToken,
        int maxBytes = DefaultMaxBytes)
    {
        if (!TryParseHttp(url, out var uri))
        {
            return new HttpResult(0, null, "只支持 http/https 图片地址");
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!string.IsNullOrWhiteSpace(authorization))
            {
                request.Headers.TryAddWithoutValidation("Authorization", authorization);
            }

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                return new HttpResult(status, null, $"HTTP {status}");
            }

            var declared = response.Content.Headers.ContentLength;
            if (declared is > 0 && declared > maxBytes)
            {
                return new HttpResult(status, null, "图片过大");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            var total = 0L;
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    return new HttpResult(status, null, "图片过大");
                }

                buffer.Write(chunk, 0, read);
            }

            var bytes = buffer.ToArray();
            return bytes.Length == 0
                ? new HttpResult(status, null, "空图片")
                : new HttpResult(status, bytes, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new HttpResult(0, null, ex.Message);
        }
    }

    public static bool TryParseHttp(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static async Task<byte[]?> ReadLocalFileAsync(
        string? path,
        CancellationToken cancellationToken,
        int maxBytes = DefaultMaxBytes)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > maxBytes)
            {
                return null;
            }

            var bytes = await File.ReadAllBytesAsync(info.FullName, cancellationToken).ConfigureAwait(false);
            return bytes.Length > 0 && bytes.Length <= maxBytes ? bytes : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>解码 base64://、data:…base64,… 或裸 base64；超限/非法直接返回 null。</summary>
    public static byte[]? TryDecodeBase64(string? text, int maxBytes = DefaultMaxBytes)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = text.Trim();
        if (value.StartsWith("base64://", StringComparison.OrdinalIgnoreCase))
        {
            value = value["base64://".Length..];
        }
        else if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = value.IndexOf(',');
            if (comma < 0 || !value[..comma].Contains("base64", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            value = value[(comma + 1)..];
        }

        // 粗略防爆：base64 长度约为字节数的 4/3；超长直接拒绝，不先解出巨型数组。
        if (value.Length > ((long)maxBytes * 4 / 3) + 16)
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(value);
            return bytes.Length > 0 && bytes.Length <= maxBytes ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
