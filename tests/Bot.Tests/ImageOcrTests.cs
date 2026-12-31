using System.Text;
using System.Text.Json.Nodes;
using Bot.Core.Abstractions;
using Bot.Core.Domain;
using Bot.Core.Vision;
using Xunit;

namespace Bot.Tests;

/// <summary>
/// 可选图片 OCR 的运行时契约：默认关闭；纯图识别失败/空/超时=整条丢弃；
/// 文字只进动态尾部与历史、不进冻结前缀；OCR 文字不驱动关键词/疑问句触发；超限截断。
/// </summary>
public sealed class ImageOcrTests
{
    private static readonly byte[] OneByte = { 1, 2, 3, 4 };

    private static Harness Create(FakeOcrEngine ocr, Action<JsonObject>? tweak = null) =>
        new(tweakParameters: p =>
        {
            p["image_recognition_mode"] = "ocr";
            tweak?.Invoke(p);
        }, ocr: ocr);

    private static void UseBytes(Harness h, byte[]? bytes = null)
    {
        var data = bytes ?? OneByte;
        h.Adapter.ImageLoader = (_, _) => Task.FromResult<byte[]?>(data);
    }

    private static Task WaitPendingAsync(Harness h) =>
        Harness.WaitUntilAsync(() => h.Runtime.Snapshot().Any(c => c.PendingCount > 0));

    private static async Task<T> WaitPendingAndTickAsync<T>(Harness h, Func<T> read)
    {
        await WaitPendingAsync(h);
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        return read();
    }

    [Fact]
    public async Task Disabled_by_default_pure_image_is_dropped_without_touching_the_ocr_engine()
    {
        var ocr = FakeOcrEngine.Returning("不应该被识别");
        await using var h = new Harness(ocr: ocr);
        UseBytes(h);

        await h.SendImageAsync();
        await Task.Delay(150);

        Assert.Equal(0, ocr.CallCount);
        Assert.Empty(h.Model.Requests);
        Assert.Empty(h.Adapter.Sent);
        Assert.Empty(h.Runtime.Snapshot());
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.Empty(h.Identity.ListActive());
    }

    [Fact]
    public async Task Disabled_by_default_typed_message_ignores_its_image()
    {
        var ocr = FakeOcrEngine.Returning("不应该被识别");
        await using var h = new Harness(ocr: ocr);
        UseBytes(h);

        await h.SendImageAsync("在吗");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var request = Assert.Single(h.Model.Requests);
        var tail = request.Messages[^1].Content;
        Assert.Contains("在吗", tail);
        Assert.DoesNotContain(ImageTextProcessor.PromptLabel, tail);
        Assert.DoesNotContain("不应该被识别", tail);
        Assert.Equal(0, ocr.CallCount);
    }

    [Fact]
    public async Task Pure_image_with_readable_ocr_text_is_injected_and_can_trigger_by_mention()
    {
        var ocr = FakeOcrEngine.Returning("第 一 帧 ： 苹 果 香 蕉 橙 子");
        await using var h = Create(ocr);
        UseBytes(h);

        await h.SendImageAsync();
        await WaitPendingAndTickAsync(h, () => h.Adapter.Sent.Count);

        var request = Assert.Single(h.Model.Requests);
        var tail = request.Messages[^1].Content;
        Assert.Contains(ImageTextProcessor.PromptLabel, tail);
        Assert.Contains("第一帧：苹果香蕉橙子", tail);
        Assert.DoesNotContain("第 一 帧", tail);
        Assert.DoesNotContain("第一帧：苹果香蕉橙子", request.Messages[0].Content);
        Assert.NotEmpty(h.Adapter.Sent);
        Assert.Equal(1, ocr.CallCount);
    }

    [Fact]
    public async Task Ocr_failure_on_pure_image_is_treated_as_if_no_image_arrived()
    {
        var ocr = new FakeOcrEngine
        {
            Handler = (_, _) => Task.FromResult(OcrReadResult.Failed("decode failed")),
        };
        await using var h = Create(ocr);
        UseBytes(h);

        await h.SendImageAsync();
        await Harness.WaitUntilAsync(() => ocr.CallCount == 1);
        await Task.Delay(120);

        Assert.Empty(h.Runtime.Snapshot());
        Assert.Empty(h.Model.Requests);
        Assert.Empty(h.Adapter.Sent);
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.Empty(h.Identity.ListActive());
    }

    [Fact]
    public async Task Ocr_empty_or_punctuation_only_result_is_treated_as_no_image()
    {
        foreach (var raw in new[] { "", "  \n ", "。，！？" })
        {
            var ocr = FakeOcrEngine.Returning(raw);
            await using var h = Create(ocr);
            UseBytes(h);

            await h.SendImageAsync();
            await Harness.WaitUntilAsync(() => ocr.CallCount == 1);
            await Task.Delay(120);

            Assert.Empty(h.Runtime.Snapshot());
            Assert.Empty(h.Model.Requests);
            Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        }
    }

    [Fact]
    public async Task Ocr_failure_on_typed_message_keeps_the_typed_text_only()
    {
        var ocr = new FakeOcrEngine
        {
            Handler = (_, _) => Task.FromResult(OcrReadResult.Failed("bad image")),
        };
        await using var h = Create(ocr);
        UseBytes(h);

        await h.SendImageAsync("帮我看下");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var request = Assert.Single(h.Model.Requests);
        var tail = request.Messages[^1].Content;
        Assert.Contains("帮我看下", tail);
        Assert.DoesNotContain(ImageTextProcessor.PromptLabel, tail);
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.NotEmpty(h.Adapter.Sent);
    }

    [Fact]
    public async Task Missing_image_bytes_is_treated_as_no_image()
    {
        var ocr = FakeOcrEngine.Returning("永远不会被读到");
        await using var h = Create(ocr);
        h.Adapter.ImageLoader = (_, _) => Task.FromResult<byte[]?>(null);

        await h.SendImageAsync();
        await Task.Delay(150);

        Assert.Equal(0, ocr.CallCount);
        Assert.Empty(h.Runtime.Snapshot());
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
    }

    [Fact]
    public async Task Ocr_text_is_truncated_and_marked_without_dropping_the_message()
    {
        var ocr = FakeOcrEngine.Returning(new string('长', 400));
        await using var h = Create(ocr, p => p["image_ocr_max_chars"] = 20);
        UseBytes(h);

        await h.SendImageAsync("总结一下");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var request = Assert.Single(h.Model.Requests);
        var tail = request.Messages[^1].Content;
        Assert.Contains("总结一下", tail);
        Assert.Contains(new string('长', 20), tail);
        Assert.DoesNotContain("（已截断）", tail);
        Assert.Contains(new string('长', 20) + "…", tail);
        Assert.DoesNotContain(new string('长', 21), tail);
    }

    [Fact]
    public async Task Ocr_text_does_not_drive_keyword_or_question_trigger()
    {
        var ocr = FakeOcrEngine.Returning("火锅店几点关门？");
        await using var h = Create(ocr, p =>
        {
            p["trigger_keywords"] = new JsonArray("火锅");
            p["reply_probability"] = 1.0;
            p["question_reply_probability"] = 1.0;
        });
        UseBytes(h);

        await h.SendImageAsync(content: "", mention: false);
        await WaitPendingAsync(h);
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Empty(h.Model.Requests);
        Assert.Empty(h.Adapter.Sent);
    }

    [Fact]
    public async Task Ocr_text_stays_in_dynamic_tail_and_never_breaks_prefix_or_cache()
    {
        var ocr = FakeOcrEngine.Returning("图片里的文字");
        await using var h = Create(ocr);
        UseBytes(h);

        await h.SendImageAsync("看图");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var first = Assert.Single(h.Model.Requests);
        var prefix = first.Messages[0].Content;
        Assert.DoesNotContain("图片里的文字", prefix);
        Assert.Contains("图片里的文字", first.Messages[^1].Content);
        var hashBefore = h.Db.ScalarString("SELECT prefix_hash FROM session LIMIT 1");

        await h.TurnAsync("然后呢");

        var second = h.Model.Requests[^1];
        Assert.Equal(prefix, second.Messages[0].Content);
        Assert.Equal(hashBefore, h.Db.ScalarString("SELECT prefix_hash FROM session LIMIT 1"));
        // 第一轮尾部整体进了历史，第二轮仍能看到 OCR 文字（缓存命中区）。
        Assert.Contains(second.Messages, m => m.Role == "user" && m.Content.Contains("图片里的文字"));
    }

    [Fact]
    public async Task Blocked_keyword_inside_ocr_text_prevents_that_image_from_being_injected()
    {
        var ocr = FakeOcrEngine.Returning("这是机密内容");
        await using var h = Create(ocr, p => p["blocked_keywords"] = new JsonArray("机密"));
        UseBytes(h);

        await h.SendImageAsync("解释下");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var tail = Assert.Single(h.Model.Requests).Messages[^1].Content;
        Assert.Contains("解释下", tail);
        Assert.DoesNotContain("机密", tail);
        Assert.DoesNotContain(ImageTextProcessor.PromptLabel, tail);
    }

    [Fact]
    public async Task Max_images_per_message_limits_ocr_calls_and_injected_text()
    {
        var ocr = new FakeOcrEngine
        {
            Handler = (bytes, _) => Task.FromResult(OcrReadResult.Success("文字" + Encoding.UTF8.GetString(bytes))),
        };
        await using var h = Create(ocr); // image_ocr_max_images 默认 1
        h.Adapter.ImageLoader = (image, _) =>
            Task.FromResult<byte[]?>(Encoding.UTF8.GetBytes(image.Url ?? "?"));

        await h.SendImageAsync("看看两张图", images: new[]
        {
            new IncomingImage { Url = "first" },
            new IncomingImage { Url = "second" },
        });
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var tail = Assert.Single(h.Model.Requests).Messages[^1].Content;
        Assert.Equal(1, ocr.CallCount);
        Assert.Contains("文字first", tail);
        Assert.DoesNotContain("文字second", tail);
    }

    [Fact]
    public async Task Ocr_timeout_on_pure_image_is_dropped_without_delay_or_side_effects()
    {
        var ocr = new FakeOcrEngine
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return OcrReadResult.Success("never");
            },
        };
        await using var h = Create(ocr, p => p["image_ocr_timeout_ms"] = 500);
        UseBytes(h);

        var started = Environment.TickCount64;
        await h.SendImageAsync();
        await Harness.WaitUntilAsync(() => ocr.CallCount == 1);
        await Task.Delay(900);

        Assert.InRange(Environment.TickCount64 - started, 0, 5000);
        Assert.Empty(h.Runtime.Snapshot());
        Assert.Empty(h.Model.Requests);
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.Empty(h.Identity.ListActive());
    }

    [Fact]
    public async Task Slow_ocr_does_not_block_a_typed_message_reply()
    {
        var ocr = new FakeOcrEngine
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return OcrReadResult.Success("never");
            },
        };
        await using var h = Create(ocr, p => p["image_ocr_timeout_ms"] = 500);
        UseBytes(h);

        await h.SendImageAsync("先回我这句");
        h.Clock.Advance(5);
        var started = Environment.TickCount64;
        await h.Runtime.TickAsync();
        var elapsed = Environment.TickCount64 - started;

        Assert.True(elapsed < 2000, $"等待图片 OCR 不应阻塞回复，实际 {elapsed}ms");
        var tail = Assert.Single(h.Model.Requests).Messages[^1].Content;
        Assert.Contains("先回我这句", tail);
        Assert.DoesNotContain(ImageTextProcessor.PromptLabel, tail);
        Assert.NotEmpty(h.Adapter.Sent);
    }
}
