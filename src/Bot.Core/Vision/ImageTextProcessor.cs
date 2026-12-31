using System.Text;
using System.Text.RegularExpressions;

namespace Bot.Core.Vision;

public sealed record ImageTextNormalization(string Text, bool Truncated)
{
    public bool IsEmpty => string.IsNullOrEmpty(Text);

    public static readonly ImageTextNormalization Empty = new(string.Empty, false);
}

/// <summary>
/// OCR 文本规范化与截断（纯函数，便于单测）。
/// <para>
/// Windows OCR 会在汉字之间插空格（实测输出“第 一 帧 ： 苹 果 香 蕉”），直接计数会放大字符数、
/// 也增加 token；这里先合并空白、去掉汉字/中文标点相邻的空格，再按字符上限截断。
/// </para>
/// </summary>
public static class ImageTextProcessor
{
    public const string PromptLabel = "【图片OCR文字（可能有误）】";

    public const string TruncatedLabel = "（已截断）";

    public const string TruncatedMarker = "…" + TruncatedLabel;

    private static readonly Regex WhitespaceRun = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex InvisibleFormatChars = new(@"[\u200B-\u200D\uFEFF]", RegexOptions.Compiled);

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var unified = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = new List<string>();
        foreach (var rawLine in unified.Split('\n'))
        {
            var line = NormalizeLine(rawLine);
            if (line.Length > 0)
            {
                lines.Add(line);
            }
        }

        return string.Join('\n', lines).Trim();
    }

    /// <summary>是否还有可读内容（至少一个汉字/字母/数字）；纯标点/乱码符号按无文字处理。</summary>
    public static bool HasReadableContent(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 规范化后按字符数（Unicode 标量，不切坏代理对）截断；截断时追加“已截断”标记。
    /// 结果为空或没有可读内容时返回 Empty，由调用方按“没有图片”处理。
    /// </summary>
    public static ImageTextNormalization NormalizeAndTruncate(string? raw, int maxChars)
    {
        var normalized = Normalize(raw);
        if (!HasReadableContent(normalized))
        {
            return ImageTextNormalization.Empty;
        }

        var limit = Math.Max(1, maxChars);
        var runes = normalized.EnumerateRunes().ToArray();
        if (runes.Length <= limit)
        {
            return new ImageTextNormalization(normalized, false);
        }

        var builder = new StringBuilder(limit + TruncatedMarker.Length);
        for (var i = 0; i < limit; i++)
        {
            builder.Append(runes[i].ToString());
        }

        var head = builder.ToString().TrimEnd();
        return new ImageTextNormalization(head + TruncatedMarker, true);
    }

    /// <summary>注入对话时只保留省略号，去掉“（已截断）”字样。</summary>
    public static string StripTruncatedLabel(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.EndsWith(TruncatedLabel, StringComparison.Ordinal)
            ? text[..^TruncatedLabel.Length]
            : text;
    }

    private static string NormalizeLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return string.Empty;
        }

        var cleaned = InvisibleFormatChars.Replace(line, string.Empty);
        var collapsed = WhitespaceRun.Replace(cleaned, " ").Trim();
        if (collapsed.Length == 0)
        {
            return string.Empty;
        }

        var runes = collapsed.EnumerateRunes().ToArray();
        var builder = new StringBuilder(collapsed.Length);
        for (var i = 0; i < runes.Length; i++)
        {
            var rune = runes[i];
            if (rune.Value != ' ')
            {
                builder.Append(rune.ToString());
                continue;
            }

            // collapsed 已把连续空白压成一个空格，所以前后一定非空格。
            var previous = runes[i - 1];
            var next = runes[i + 1];
            if (!IsCjkLike(previous) && !IsCjkLike(next))
            {
                builder.Append(' ');
            }
        }

        return builder.ToString().Trim();
    }

    /// <summary>汉字、假名、谚文、中文标点与全角字符：这些字符相邻的空格是 OCR 加出来的噪音。</summary>
    private static bool IsCjkLike(Rune rune)
    {
        var value = rune.Value;
        return (value >= 0x2E80 && value <= 0x2FFF)
               || (value >= 0x3000 && value <= 0x303F)
               || (value >= 0x3040 && value <= 0x30FF)
               || (value >= 0x3100 && value <= 0x312F)
               || (value >= 0x31A0 && value <= 0x31BF)
               || (value >= 0x3400 && value <= 0x4DBF)
               || (value >= 0x4E00 && value <= 0x9FFF)
               || (value >= 0xF900 && value <= 0xFAFF)
               || (value >= 0xFF00 && value <= 0xFFEF)
               || (value >= 0x20000 && value <= 0x2FA1F);
    }
}
