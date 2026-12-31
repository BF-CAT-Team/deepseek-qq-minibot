using System.Text.Json.Nodes;
using Bot.Core.Config;
using Bot.Core.Vision;
using Xunit;

namespace Bot.Tests;

/// <summary>图片指纹、识图摘要规范化/截断、参数档位与旧 OCR 开关迁移。</summary>
public sealed class VisionFingerprintTests
{
    private const string PngSha256 = "c414cd0e204de974f73753c7e28d7638e7b3691bb8b1a2bab6b25bb7fed7ce77";
    private const string PngMd5 = "2cd8bde463f5d82aae0f0cec061d6b8f";

    [Fact]
    public void Png_fingerprint_matches_known_hashes_and_dimensions()
    {
        var fp = ImageFingerprint.Compute(Harness.TestPng);

        Assert.Equal(PngSha256, fp.Sha256);
        Assert.Equal(PngMd5, fp.Md5);
        Assert.Equal("png", fp.Format);
        Assert.Equal("image/png", fp.ContentType);
        Assert.Equal("png", fp.Extension);
        Assert.Equal(70, fp.ByteSize);
        Assert.Equal(1, fp.Width);
        Assert.Equal(1, fp.Height);
        Assert.True(fp.IsSupported);
    }

    [Fact]
    public void Different_bytes_produce_different_hashes()
    {
        var other = Harness.TestPng.Concat(new byte[] { 0 }).ToArray();

        var first = ImageFingerprint.Compute(Harness.TestPng);
        var second = ImageFingerprint.Compute(other);

        Assert.NotEqual(first.Sha256, second.Sha256);
        Assert.NotEqual(first.Md5, second.Md5);
        Assert.Equal(first.Format, second.Format);
    }

    [Fact]
    public void Non_image_bytes_are_unknown_and_not_supported()
    {
        var fp = ImageFingerprint.Compute(new byte[] { 1, 2, 3, 4 });

        Assert.Equal("unknown", fp.Format);
        Assert.False(fp.IsSupported);
        Assert.Null(fp.Width);
        Assert.Null(fp.Height);
    }

    [Fact]
    public void Gif_header_is_detected_with_dimensions()
    {
        // GIF89a + 宽 3、高 2（小端）+ 其余字段占位。
        var gif = new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x03, 0x00, 0x02, 0x00, 0x00, 0x00 };

        var fp = ImageFingerprint.Compute(gif);

        Assert.Equal("gif", fp.Format);
        Assert.Equal("image/gif", fp.ContentType);
        Assert.Equal(3, fp.Width);
        Assert.Equal(2, fp.Height);
        Assert.True(fp.IsSupported);
    }

    [Fact]
    public void Cache_key_is_stable_and_depends_on_profile()
    {
        var a = ImageFingerprint.BuildCacheKey(PngSha256, "deepseek-flash|low|30|v1-abc");
        var b = ImageFingerprint.BuildCacheKey(PngSha256, "deepseek-flash|low|30|v1-abc");
        var c = ImageFingerprint.BuildCacheKey(PngSha256, "deepseek-flash|low|50|v1-abc");
        var d = ImageFingerprint.BuildCacheKey(PngSha256 + "0", "deepseek-flash|low|30|v1-abc");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.NotEqual(a, d);
        Assert.Equal(64, a.Length);
        Assert.True(a.All(Uri.IsHexDigit));
    }

    [Fact]
    public void Summary_normalization_keeps_full_text_without_length_truncation()
    {
        var raw = new string('长', 100);
        Assert.Equal(100, VisionSummary.Normalize(raw).Length);

        var cleaned = VisionSummary.Normalize("  “一只橘猫\n lying  on  键盘 ”  ");
        Assert.Equal("一只橘猫 lying on 键盘", cleaned);
    }

    [Fact]
    public void Prompt_truncation_is_rune_safe_and_adds_no_marker()
    {
        var full = VisionSummary.Normalize(new string('长', 100));
        Assert.Equal(100, full.Length); // 缓存/完整摘要不截断

        var prompt = VisionSummary.TruncateForPrompt(full, 20);
        Assert.True(prompt.Truncated); // 仅内部状态标记
        Assert.Equal(new string('长', 20), prompt.Text);
        Assert.DoesNotContain("…", prompt.Text);
        Assert.DoesNotContain("已截断", prompt.Text);
        Assert.DoesNotContain(new string('长', 21), prompt.Text);

        var emoji = VisionSummary.TruncateForPrompt("字😀字😀", 2);
        Assert.True(emoji.Truncated);
        Assert.Equal("字😀", emoji.Text);
        Assert.DoesNotContain('\uFFFD', emoji.Text);

        var fits = VisionSummary.TruncateForPrompt("短摘要", 30);
        Assert.False(fits.Truncated);
        Assert.Equal("短摘要", fits.Text);
    }

    [Fact]
    public void Prompt_truncation_is_per_line_for_multiple_images()
    {
        var combined = new string('甲', 30) + "\n" + new string('乙', 30);

        var prompt = VisionSummary.TruncateForPrompt(combined, 20);

        Assert.True(prompt.Truncated);
        Assert.Equal(new string('甲', 20) + "\n" + new string('乙', 20), prompt.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n ")]
    [InlineData("。，、；：！？…")]
    [InlineData("\"\"''")]
    public void Punctuation_or_empty_summary_is_treated_as_empty(string raw)
    {
        Assert.Equal(string.Empty, VisionSummary.Normalize(raw));
    }

    [Fact]
    public void Prompt_uses_max_chars_placeholder_and_custom_template()
    {
        var builtIn = VisionSummary.BuildPrompt(30, null);
        var custom = VisionSummary.BuildPrompt(45, "只概括主体，不超过{max_chars}字。");

        Assert.Contains("30", builtIn);
        Assert.Equal("只概括主体，不超过45字。", custom);
    }

    [Fact]
    public void Profile_changes_with_model_detail_chars_or_prompt()
    {
        var prompt30 = VisionSummary.BuildPrompt(30, null);
        var prompt31 = VisionSummary.BuildPrompt(31, null);

        var baseline = VisionSummary.BuildProfile("deepseek-flash", "low", 30, prompt30);

        Assert.Equal(baseline, VisionSummary.BuildProfile("deepseek-flash", "low", 30, prompt30));
        Assert.NotEqual(baseline, VisionSummary.BuildProfile("deepseek-flash", "original", 30, prompt30));
        Assert.NotEqual(baseline, VisionSummary.BuildProfile("deepseek-flash", "low", 30, prompt31));
        Assert.NotEqual(baseline, VisionSummary.BuildProfile("other-model", "low", 30, prompt30));
        Assert.Contains("deepseek-flash|low|30|v1-", baseline);
    }

    [Fact]
    public void Mode_switches_exclusive_flags()
    {
        var ocr = new EffectiveConfig(ConfigResolver.Resolve(Presets.Balanced,
            new JsonObject { ["image_recognition_mode"] = "ocr" }, null));
        Assert.True(ocr.ImageOcrEnabled);
        Assert.False(ocr.ImageDsEnabled);

        var ds = new EffectiveConfig(ConfigResolver.Resolve(Presets.Balanced,
            new JsonObject { ["image_recognition_mode"] = "ds" }, null));
        Assert.False(ds.ImageOcrEnabled);
        Assert.True(ds.ImageDsEnabled);

        var off = new EffectiveConfig(ConfigResolver.Resolve(Presets.Balanced, null, null));
        Assert.Equal("off", off.ImageRecognitionMode);
        Assert.False(off.ImageOcrEnabled);
        Assert.False(off.ImageDsEnabled);
    }

    [Fact]
    public void Unknown_mode_falls_back_to_off_with_warning()
    {
        var warnings = new List<string>();
        var resolved = ConfigResolver.Resolve(Presets.Balanced,
            new JsonObject { ["image_recognition_mode"] = "vision" }, null, warnings);

        Assert.Equal("off", resolved.GetString("image_recognition_mode"));
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void Legacy_image_ocr_enabled_is_migrated_for_global_and_per_chat()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, """
            {
              "parameters": { "image_ocr_enabled": true },
              "chats": {
                "group-a": { "parameters": { "image_ocr_enabled": false } },
                "group-b": { "parameters": { "image_ocr_enabled": true } }
              }
            }
            """);
        try
        {
            var settings = SettingsStore.Load(path, out var error);

            Assert.Null(error);
            Assert.Equal("ocr", settings.Parameters["image_recognition_mode"]?.GetValue<string>());
            Assert.False(settings.Parameters.ContainsKey("image_ocr_enabled"));
            Assert.Equal("off", settings.Chats["group-a"].Parameters["image_recognition_mode"]?.GetValue<string>());
            Assert.Equal("ocr", settings.Chats["group-b"].Parameters["image_recognition_mode"]?.GetValue<string>());
            Assert.False(settings.Chats["group-a"].Parameters.ContainsKey("image_ocr_enabled"));

            var resolved = ConfigResolver.Resolve(settings.Preset, settings.Parameters, null);
            Assert.True(new EffectiveConfig(resolved).ImageOcrEnabled);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // 忽略临时目录清理失败
            }
        }
    }

    [Fact]
    public void New_mode_in_config_is_not_overwritten_by_legacy_key()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, """
            {
              "parameters": { "image_ocr_enabled": true, "image_recognition_mode": "ds" }
            }
            """);
        try
        {
            var settings = SettingsStore.Load(path, out _);

            Assert.Equal("ds", settings.Parameters["image_recognition_mode"]?.GetValue<string>());
            Assert.False(settings.Parameters.ContainsKey("image_ocr_enabled"));
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
            }
        }
    }
}
