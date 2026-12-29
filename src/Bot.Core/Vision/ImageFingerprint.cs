using System.Security.Cryptography;
using System.Text;

namespace Bot.Core.Vision;

/// <summary>图片内容指纹与基本格式信息。所有字段都只由字节内容决定，与文件名/平台 URL 无关。</summary>
public sealed record ImageFingerprintInfo(
    string Sha256,
    string Md5,
    string Format,
    string Extension,
    string ContentType,
    int ByteSize,
    int? Width,
    int? Height)
{
    /// <summary>DeepSeek 图像理解支持的格式：JPEG / PNG / GIF / WebP。</summary>
    public bool IsSupported => Format is "jpeg" or "png" or "gif" or "webp";
}

/// <summary>
/// 图片指纹：SHA-256（缓存主键的一部分）+ MD5（展示/兼容）+ 格式 + 尺寸。
/// <para>
/// 只做“字节完全相同”的精确去重；不做感知哈希。同模板不同文字的表情包在感知哈希下可能被判成同一张，
/// 误命中比多一次调用更糟。尺寸解析只为界面展示，解析失败不影响识别与缓存。
/// </para>
/// </summary>
public static class ImageFingerprint
{
    public static ImageFingerprintInfo Compute(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
        var (format, extension, contentType) = DetectFormat(bytes);
        var (width, height) = TryReadDimensions(bytes, format);
        return new ImageFingerprintInfo(sha, md5, format, extension, contentType, bytes.Length, width, height);
    }

    /// <summary>缓存键 = SHA-256(图片内容哈希 + "|" + 参数档位)，稳定且不含路径字符。</summary>
    public static string BuildCacheKey(string sha256, string profile)
    {
        var raw = Encoding.UTF8.GetBytes(sha256 + "|" + profile);
        return Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
    }

    private static (string Format, string Extension, string ContentType) DetectFormat(byte[] bytes)
    {
        if (bytes.Length >= 8
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return ("png", "png", "image/png");
        }

        if (bytes.Length >= 6
            && bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F'
            && bytes[3] == '8' && (bytes[4] == '7' || bytes[4] == '9') && bytes[5] == 'a')
        {
            return ("gif", "gif", "image/gif");
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ("jpeg", "jpg", "image/jpeg");
        }

        if (bytes.Length >= 12
            && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F'
            && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
        {
            return ("webp", "webp", "image/webp");
        }

        return ("unknown", "bin", "application/octet-stream");
    }

    private static (int? Width, int? Height) TryReadDimensions(byte[] bytes, string format)
    {
        try
        {
            return format switch
            {
                "png" => Png(bytes),
                "gif" => Gif(bytes),
                "jpeg" => Jpeg(bytes),
                "webp" => WebP(bytes),
                _ => (null, null),
            };
        }
        catch
        {
            return (null, null);
        }
    }

    private static (int?, int?) Png(byte[] bytes)
    {
        if (bytes.Length < 24)
        {
            return (null, null);
        }

        var width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        var height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        return Valid(width, height);
    }

    private static (int?, int?) Gif(byte[] bytes)
    {
        if (bytes.Length < 10)
        {
            return (null, null);
        }

        var width = bytes[6] | (bytes[7] << 8);
        var height = bytes[8] | (bytes[9] << 8);
        return Valid(width, height);
    }

    private static (int?, int?) Jpeg(byte[] bytes)
    {
        var index = 2;
        while (index + 3 < bytes.Length)
        {
            if (bytes[index] != 0xFF)
            {
                index++;
                continue;
            }

            var marker = bytes[index + 1];
            if (marker == 0xFF)
            {
                index++;
                continue;
            }

            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                index += 2;
                continue;
            }

            if (marker == 0xD9 || marker == 0xDA)
            {
                break;
            }

            var length = (bytes[index + 2] << 8) | bytes[index + 3];
            if (length < 2)
            {
                break;
            }

            var isSof = marker is (>= 0xC0 and <= 0xC3) or (>= 0xC5 and <= 0xC7)
                or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF);
            if (isSof)
            {
                if (index + 8 < bytes.Length)
                {
                    var height = (bytes[index + 5] << 8) | bytes[index + 6];
                    var width = (bytes[index + 7] << 8) | bytes[index + 8];
                    return Valid(width, height);
                }

                break;
            }

            index += 2 + length;
        }

        return (null, null);
    }

    private static (int?, int?) WebP(byte[] bytes)
    {
        if (bytes.Length < 30)
        {
            return (null, null);
        }

        var fourcc = Encoding.ASCII.GetString(bytes, 12, 4);
        if (fourcc == "VP8X")
        {
            var width = 1 + (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16));
            var height = 1 + (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16));
            return Valid(width, height);
        }

        if (fourcc == "VP8 ")
        {
            if (bytes.Length < 30 || bytes[23] != 0x9D || bytes[24] != 0x01 || bytes[25] != 0x2A)
            {
                return (null, null);
            }

            var width = (bytes[26] | (bytes[27] << 8)) & 0x3FFF;
            var height = (bytes[28] | (bytes[29] << 8)) & 0x3FFF;
            return Valid(width, height);
        }

        if (fourcc == "VP8L")
        {
            if (bytes.Length < 25 || bytes[20] != 0x2F)
            {
                return (null, null);
            }

            var bits = (uint)(bytes[21] | (bytes[22] << 8) | (bytes[23] << 16) | (bytes[24] << 24));
            var width = (int)(bits & 0x3FFF) + 1;
            var height = (int)((bits >> 14) & 0x3FFF) + 1;
            return Valid(width, height);
        }

        return (null, null);
    }

    private static (int?, int?) Valid(int width, int height) =>
        width is > 0 and <= 65535 && height is > 0 and <= 65535 ? (width, height) : (null, null);
}
