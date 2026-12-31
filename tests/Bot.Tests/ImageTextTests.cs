using System.Text.Json.Nodes;
using Bot.Core.Config;
using Bot.Core.Vision;
using Xunit;

namespace Bot.Tests;

/// <summary>OCR 文本的规范化、空结果判定与截断（不依赖真实 OCR 引擎）。</summary>
public sealed class ImageTextTests
{
    [Fact]
    public void Normalize_removes_spaces_inserted_between_chinese_characters()
    {
        // 实测 Windows.Media.Ocr 对中文的输出就是这种“逐字带空格”的形态。
        const string raw = "第 一 帧 ： 苹 果 香 蕉 橙 子";

        Assert.Equal("第一帧：苹果香蕉橙子", ImageTextProcessor.Normalize(raw));
        Assert.Equal("第一帧：苹果香蕉橙子", ImageTextProcessor.NormalizeAndTruncate(raw, 300).Text);
    }

    [Fact]
    public void Normalize_keeps_spaces_between_latin_words_and_collapses_blank_lines()
    {
        const string raw = "Hello   world\r\n\r\n 你好 ，世界\t！ ";

        Assert.Equal("Hello world\n你好，世界！", ImageTextProcessor.Normalize(raw));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n \r\n")]
    [InlineData("。，、；：！？…")]
    [InlineData("  - _ = + / \\ | ")]
    public void Punctuation_or_empty_result_is_treated_as_no_text(string raw)
    {
        var normalized = ImageTextProcessor.NormalizeAndTruncate(raw, 300);

        Assert.True(normalized.IsEmpty);
        Assert.False(normalized.Truncated);
    }

    [Fact]
    public void Truncate_limits_to_max_chars_and_marks_incomplete_text()
    {
        var raw = new string('字', 150);

        var normalized = ImageTextProcessor.NormalizeAndTruncate(raw, 100);

        Assert.True(normalized.Truncated);
        Assert.StartsWith(new string('字', 100), normalized.Text);
        Assert.EndsWith(ImageTextProcessor.TruncatedMarker, normalized.Text);
        Assert.Equal(100 + ImageTextProcessor.TruncatedMarker.Length, normalized.Text.Length);
        Assert.Equal(new string('字', 100) + "…", ImageTextProcessor.StripTruncatedLabel(normalized.Text));
    }

    [Fact]
    public void Truncate_does_not_split_surrogate_pairs()
    {
        var normalized = ImageTextProcessor.NormalizeAndTruncate("字😀字😀", 2);

        Assert.True(normalized.Truncated);
        Assert.StartsWith("字😀", normalized.Text);
        Assert.DoesNotContain('\uFFFD', normalized.Text);
    }

    [Fact]
    public void Exactly_at_the_limit_is_not_marked_as_truncated()
    {
        var normalized = ImageTextProcessor.NormalizeAndTruncate(new string('字', 100), 100);

        Assert.False(normalized.Truncated);
        Assert.Equal(100, normalized.Text.Length);
    }

    [Fact]
    public void Base64_decoder_accepts_common_prefixes_and_rejects_garbage()
    {
        var bytes = new byte[] { 1, 2, 3, 4 };
        var b64 = Convert.ToBase64String(bytes);

        Assert.Equal(bytes, ImageFetch.TryDecodeBase64("base64://" + b64));
        Assert.Equal(bytes, ImageFetch.TryDecodeBase64("data:image/png;base64," + b64));
        Assert.Equal(bytes, ImageFetch.TryDecodeBase64(b64));
        Assert.Null(ImageFetch.TryDecodeBase64("not base64"));
        Assert.Null(ImageFetch.TryDecodeBase64(b64, maxBytes: 3));
    }

    [Theory]
    [InlineData("https://example.com/a.png", true)]
    [InlineData("http://127.0.0.1:3001/a.gif", true)]
    [InlineData("file:///C:/a.png", false)]
    [InlineData("ftp://example.com/a.png", false)]
    [InlineData("/relative/a.png", false)]
    public void ImageFetch_only_accepts_http_and_https(string url, bool expected)
    {
        Assert.Equal(expected, ImageFetch.TryParseHttp(url, out _));
    }

    [Fact]
    public void Ocr_max_chars_accepts_20_and_clamps_smaller_values_to_20()
    {
        var warnings = new List<string>();
        var accepted = ConfigResolver.Resolve(
            Presets.Balanced,
            new JsonObject { ["image_ocr_max_chars"] = 20 },
            null,
            warnings);

        Assert.Empty(warnings);
        Assert.Equal(20, accepted.GetInt("image_ocr_max_chars"));

        warnings.Clear();
        var clamped = ConfigResolver.Resolve(
            Presets.Balanced,
            new JsonObject { ["image_ocr_max_chars"] = 19 },
            null,
            warnings);

        Assert.Equal(20, clamped.GetInt("image_ocr_max_chars"));
        Assert.Single(warnings);
    }
}
