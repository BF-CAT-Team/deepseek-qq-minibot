using System.Diagnostics;
using System.Text.Json.Nodes;
using Bot.Core.Abstractions;
using Bot.Core.Domain;
using Bot.Core.Vision;
using Xunit;

namespace Bot.Tests;

/// <summary>
/// DeepSeek 识图的运行时契约：模式互斥、只识别真正进入对话的图片（回复/背景/环境历史；@/回复机器人的纯图）、摘要只进动态尾部/历史、
/// 按图片哈希 + 参数档位缓存、命中不再调用 API、并发单飞、失败/超时降级、每日调用上限。
/// </summary>
public sealed class VisionRecognitionTests
{
    private static Harness Create(FakeVisionEngine vision, Action<JsonObject>? tweak = null) =>
        new(tweakParameters: p =>
        {
            p["image_recognition_mode"] = "ds";
            tweak?.Invoke(p);
        }, vision: vision);

    private static void UseBytes(Harness h, byte[]? bytes = null)
    {
        var data = bytes ?? Harness.TestPng;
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
    public async Task Disabled_by_default_pure_image_is_dropped_without_calling_vision()
    {
        var vision = FakeVisionEngine.Returning("不应该被识别");
        await using var h = new Harness(vision: vision);
        UseBytes(h);

        await h.SendImageAsync();
        await Task.Delay(150);

        Assert.Equal(0, vision.CallCount);
        Assert.Empty(h.Model.Requests);
        Assert.Empty(h.Adapter.Sent);
        Assert.Empty(h.Runtime.Snapshot());
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.Equal(0, h.VisionCache.CountCache(null, null));
    }

    [Fact]
    public async Task Ds_mode_recognizes_pure_image_and_injects_summary_only_into_tail()
    {
        var vision = FakeVisionEngine.Returning("一只橘猫躺在键盘上，表情无奈又搞笑");
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync();
        await WaitPendingAndTickAsync(h, () => h.Adapter.Sent.Count);

        Assert.Equal(1, vision.CallCount);
        var call = Assert.Single(vision.Calls);
        Assert.Equal("deepseek-flash", call.Model);
        Assert.Equal("low", call.Detail);
        Assert.Equal("image/png", call.ContentType);
        Assert.Contains("30", call.Prompt);
        Assert.True(call.MaxTokens >= 64);

        var request = Assert.Single(h.Model.Requests);
        Assert.Contains(VisionSummary.PromptLabel, request.Messages[^1].Content);
        Assert.Contains("一只橘猫躺在键盘上，表情无奈又搞笑", request.Messages[^1].Content);
        Assert.DoesNotContain("一只橘猫躺在键盘上，表情无奈又搞笑", request.Messages[0].Content);
        Assert.NotEmpty(h.Adapter.Sent);

        Assert.Equal(1, h.VisionCache.CountCache(null, null));
        var row = Assert.Single(h.VisionCache.ListCache(null, null, "recent", 0, 10));
        Assert.Equal("一只橘猫躺在键盘上，表情无奈又搞笑", row.Summary);
        Assert.NotNull(row.PreviewFile);
        Assert.True(File.Exists(Path.Combine(h.VisionCache.DirectoryPath, row.PreviewFile!)));
        Assert.Equal(0, row.HitCount);
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='ok' AND called=1"));
    }

    [Fact]
    public async Task Same_image_hits_cache_and_does_not_call_vision_again()
    {
        var vision = FakeVisionEngine.Returning("一只橘猫在拆家");
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("看图");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        Assert.Equal(1, vision.CallCount);

        await h.SendImageAsync("再看");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(2, h.Model.Requests.Count);
        Assert.Equal(1, vision.CallCount);
        Assert.Contains("一只橘猫在拆家", h.Model.Requests[^1].Messages[^1].Content);
        Assert.Equal(1, h.VisionCache.CountCache(null, null));
        Assert.Equal(1, h.Db.ScalarLong("SELECT hit_count FROM vision_cache LIMIT 1"));
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='hit'"));
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='ok' AND called=1"));
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='hit' AND called=1"));
    }

    [Fact]
    public async Task Vision_disclaimer_is_only_shown_for_first_image_in_session()
    {
        var vision = FakeVisionEngine.Returning("一只橘猫在拆家");
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("看图");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        Assert.Contains(VisionSummary.PromptLabel, h.Model.Requests[0].Messages[^1].Content);

        await h.SendImageAsync("再看");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var second = h.Model.Requests[^1];
        Assert.Contains(VisionSummary.ShortLabel, second.Messages[^1].Content);
        Assert.DoesNotContain(VisionSummary.PromptLabel, second.Messages[^1].Content);
        Assert.Equal(1, second.Messages.Count(m =>
            m.Content.Contains(VisionSummary.PromptLabel, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Vision_disclaimer_is_shown_again_in_a_new_session()
    {
        var vision = FakeVisionEngine.Returning("一只橘猫在拆家");
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("看图");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        await h.Runtime.ForceRotateAsync(Harness.ChatId);

        await h.SendImageAsync("再看");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Contains(VisionSummary.PromptLabel, h.Model.Requests[^1].Messages[^1].Content);
    }

    [Fact]
    public async Task Changing_max_chars_uses_a_new_profile_and_calls_vision_again()
    {
        var vision = FakeVisionEngine.Returning("猫");
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("第一次");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        Assert.Equal(1, vision.CallCount);

        h.Configure(s => s.Parameters["image_ds_max_chars"] = 50);
        Assert.Equal(50, h.ConfigFor().ImageDsMaxChars);

        await h.SendImageAsync("第二次");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(2, vision.CallCount);
        Assert.Equal(2, h.VisionCache.CountCache(null, null));
        Assert.Equal(2, h.VisionCache.Stats(h.Clock.UtcNow).Profiles.Count);
        Assert.Contains("50", vision.Calls[^1].Prompt);
    }

    [Fact]
    public async Task Summary_cache_keeps_full_text_while_injection_is_truncated_without_marker()
    {
        var full = new string('长', 100);
        var vision = FakeVisionEngine.Returning(full);
        await using var h = Create(vision, p => p["image_ds_max_chars"] = 20);
        UseBytes(h);

        await h.SendImageAsync("总结一下");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var tail = Assert.Single(h.Model.Requests).Messages[^1].Content;
        Assert.Contains(new string('长', 20), tail);
        Assert.DoesNotContain(new string('长', 21), tail);
        Assert.DoesNotContain("…", tail);
        Assert.DoesNotContain("已截断", tail);

        // 缓存保留模型输出全文（不截断、不追加标记），注入对话时用当前上限截断。
        var row = Assert.Single(h.VisionCache.ListCache(null, null, "recent", 0, 10));
        Assert.Equal(full, row.Summary);
        Assert.Equal(100, row.CharCount);
        Assert.Equal(1, vision.CallCount);

        // 第二轮命中缓存：不再调用 API，缓存仍是全文，注入仍是前 20 字。
        await h.SendImageAsync("再看");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(1, vision.CallCount);
        var secondTail = h.Model.Requests[^1].Messages[^1].Content;
        Assert.Contains(new string('长', 20), secondTail);
        Assert.DoesNotContain(new string('长', 21), secondTail);
        Assert.DoesNotContain("已截断", secondTail);
        var cached = Assert.Single(h.VisionCache.ListCache(null, null, "recent", 0, 10));
        Assert.Equal(full, cached.Summary);
        Assert.Equal(1, h.Db.ScalarLong("SELECT hit_count FROM vision_cache LIMIT 1"));
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='hit'"));
    }

    [Fact]
    public async Task Blocked_keyword_in_summary_skips_injection_and_cache()
    {
        var vision = FakeVisionEngine.Returning("这是机密内容");
        await using var h = Create(vision, p => p["blocked_keywords"] = new JsonArray("机密"));
        UseBytes(h);

        await h.SendImageAsync("解释下");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var tail = Assert.Single(h.Model.Requests).Messages[^1].Content;
        Assert.Contains("解释下", tail);
        Assert.DoesNotContain("机密", tail);
        Assert.DoesNotContain(VisionSummary.PromptLabel, tail);
        Assert.Equal(0, h.VisionCache.CountCache(null, null));
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='blocked' AND called=1"));
    }

    [Fact]
    public async Task Engine_failure_on_pure_image_drops_it()
    {
        var vision = new FakeVisionEngine
        {
            Handler = (_, _) => Task.FromResult(VisionReadResult.Failed("boom")),
        };
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync();
        await Harness.WaitUntilAsync(() => vision.CallCount == 1);
        await Task.Delay(150);

        Assert.Empty(h.Runtime.Snapshot());
        Assert.Empty(h.Model.Requests);
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.Equal(0, h.VisionCache.CountCache(null, null));
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='failed' AND called=1"));
    }

    [Fact]
    public async Task Engine_failure_on_typed_message_keeps_text_only()
    {
        var vision = new FakeVisionEngine
        {
            Handler = (_, _) => Task.FromResult(VisionReadResult.Failed("bad image")),
        };
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("帮我看下");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var request = Assert.Single(h.Model.Requests);
        var tail = request.Messages[^1].Content;
        Assert.Contains("帮我看下", tail);
        Assert.DoesNotContain(VisionSummary.PromptLabel, tail);
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.NotEmpty(h.Adapter.Sent);
    }

    [Fact]
    public async Task Unavailable_engine_drops_pure_image()
    {
        var vision = FakeVisionEngine.Returning("不会调用");
        vision.IsAvailable = false;
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync();
        await Task.Delay(150);

        Assert.Equal(0, vision.CallCount);
        Assert.Empty(h.Runtime.Snapshot());
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
    }

    [Fact]
    public async Task Daily_call_limit_blocks_only_the_next_real_call_not_cache_hits()
    {
        var vision = FakeVisionEngine.Returning("猫");
        await using var h = Create(vision, p => p["image_ds_daily_max_calls"] = 1);
        UseBytes(h);

        await h.SendImageAsync("第一张");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        Assert.Equal(1, vision.CallCount);

        // 同一张图的缓存命中不占用每日调用上限。
        UseBytes(h, Harness.TestPng);
        await h.SendImageAsync("同一张");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        Assert.Equal(1, vision.CallCount);
        Assert.Contains("猫", h.Model.Requests[^1].Messages[^1].Content);

        // 换一张不同的图：达到上限，不再调用、不注入摘要。
        UseBytes(h, Harness.TestPng.Concat(new byte[] { 0 }).ToArray());
        await h.SendImageAsync("第二张");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        Assert.Equal(1, vision.CallCount);
        Assert.DoesNotContain(VisionSummary.PromptLabel, h.Model.Requests[^1].Messages[^1].Content);
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='limit' AND called=0"));
    }

    [Fact]
    public async Task Cache_disabled_still_recognizes_but_writes_nothing()
    {
        var vision = FakeVisionEngine.Returning("一只狗");
        await using var h = Create(vision, p => p["image_cache_enabled"] = false);
        UseBytes(h);

        await h.SendImageAsync("看图");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        await h.SendImageAsync("再看");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(2, vision.CallCount);
        Assert.Equal(0, h.VisionCache.CountCache(null, null));
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='hit'"));
        Assert.Contains("一只狗", h.Model.Requests[^1].Messages[^1].Content);
    }

    [Fact]
    public async Task Cache_store_image_false_skips_preview_file()
    {
        var vision = FakeVisionEngine.Returning("一只狗");
        await using var h = Create(vision, p => p["image_cache_store_image"] = false);
        UseBytes(h);

        await h.SendImageAsync("看图");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        var row = Assert.Single(h.VisionCache.ListCache(null, null, "recent", 0, 10));
        Assert.Null(row.PreviewFile);
        Assert.Empty(Directory.GetFiles(h.VisionCache.DirectoryPath));
    }

    [Fact]
    public async Task Concurrent_same_image_calls_engine_once_and_reuses_result()
    {
        var vision = new FakeVisionEngine
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(300, ct);
                return VisionReadResult.Success("一张表情包");
            },
        };
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("第一张");
        await h.SendImageAsync("第二张");
        Assert.Equal(0, vision.CallCount); // 入站不调用，轮到回复时才识别
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(1, vision.CallCount);
        Assert.Equal(1, h.VisionCache.CountCache(null, null));
        Assert.Equal(1, h.Db.ScalarLong("SELECT hit_count FROM vision_cache LIMIT 1"));
        Assert.Contains("一张表情包", h.Model.Requests[^1].Messages[^1].Content);
    }

    [Fact]
    public async Task Ds_mode_does_not_call_vision_for_unaddressed_pure_image_in_inactive_chat()
    {
        var vision = FakeVisionEngine.Returning("不应该被识别");
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync(content: "", mention: false);
        await Task.Delay(200);

        Assert.Equal(0, vision.CallCount);
        Assert.Empty(h.Model.Requests);
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.Equal(0, h.VisionCache.CountCache(null, null));
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log"));
    }

    [Fact]
    public async Task Ds_mode_does_not_call_vision_for_non_triggered_typed_message_in_inactive_chat()
    {
        var vision = FakeVisionEngine.Returning("不应该被识别");
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("今天天气不错", mention: false);
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(0, vision.CallCount);
        Assert.Empty(h.Model.Requests);
        Assert.Equal(0, h.VisionCache.CountCache(null, null));
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log"));
    }

    [Fact]
    public async Task Ds_mode_waits_for_vision_and_includes_summary_in_triggered_reply()
    {
        var vision = new FakeVisionEngine
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(200, ct);
                return VisionReadResult.Success("一张猫图");
            },
        };
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("看图");
        Assert.Equal(0, vision.CallCount); // 入站阶段不调用
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(1, vision.CallCount);
        var tail = Assert.Single(h.Model.Requests).Messages[^1].Content;
        Assert.Contains(VisionSummary.PromptLabel, tail);
        Assert.Contains("一张猫图", tail);
        Assert.NotEmpty(h.Adapter.Sent);
    }

    [Fact]
    public async Task Ds_mode_recognizes_pure_image_only_when_captured_as_ambient_in_active_session()
    {
        var vision = FakeVisionEngine.Returning("一只橘猫");
        await using var h = Create(vision, p => p["active_tick_sec"] = 0);
        UseBytes(h);

        await h.TurnAsync("在吗"); // 打开并激活会话
        Assert.Equal(0, vision.CallCount);

        await h.SendImageAsync(content: "", mention: false); // 活跃会话里的纯图（未 @）
        Assert.Equal(0, vision.CallCount); // 入站不调用
        await WaitPendingAsync(h);
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        // 走 CaptureAmbient：确定要并入环境历史之前才识图一次
        Assert.Equal(1, vision.CallCount);
        Assert.Equal(1, h.VisionCache.CountCache(null, null));

        await h.TurnAsync("刚才那张图是什么");
        Assert.Contains(h.Model.Requests[^1].Messages, m => m.Content.Contains("一只橘猫"));
        Assert.Equal(1, vision.CallCount); // 同一消息不会重复识图
    }

    [Fact]
    public async Task Background_image_is_recognized_only_when_included_in_triggered_reply()
    {
        var vision = FakeVisionEngine.Returning("背景里的猫图");
        await using var h = Create(vision);
        UseBytes(h);

        await h.SendImageAsync("随便说一句", mention: false); // 不触发，暂不识图
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        Assert.Equal(0, vision.CallCount);

        await h.SendAsync("看看这个", mention: true); // 触发回复，上一条作为背景被带入
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(1, vision.CallCount);
        var tail = h.Model.Requests[^1].Messages[^1].Content;
        Assert.Contains(VisionSummary.PromptLabel, tail);
        Assert.Contains("背景里的猫图", tail);
    }

    [Fact]
    public async Task Vision_timeout_on_pure_image_is_dropped_without_side_effects()
    {
        var vision = new FakeVisionEngine
        {
            Handler = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return VisionReadResult.Success("never");
            },
        };
        await using var h = Create(vision, p => p["image_ds_timeout_ms"] = 3000);
        UseBytes(h);

        var started = Environment.TickCount64;
        await h.SendImageAsync();
        await Harness.WaitUntilAsync(() => vision.CallCount == 1);
        await Task.Delay(3400);

        Assert.InRange(Environment.TickCount64 - started, 0, 8000);
        Assert.Empty(h.Runtime.Snapshot());
        Assert.Empty(h.Model.Requests);
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.Equal(0, h.VisionCache.CountCache(null, null));
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE result='timeout' AND called=1"));
    }

    [Fact]
    public async Task Ocr_mode_does_not_call_vision()
    {
        var vision = FakeVisionEngine.Returning("不应该被识别");
        var ocr = FakeOcrEngine.Returning("图片里的文字");
        var h = new Harness(tweakParameters: p => p["image_recognition_mode"] = "ocr", ocr: ocr, vision: vision);
        await using var _ = h;
        UseBytes(h);

        await h.SendImageAsync("看图");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();

        Assert.Equal(0, vision.CallCount);
        Assert.Equal(1, ocr.CallCount);
        Assert.Contains(ImageTextProcessor.PromptLabel, h.Model.Requests.Single().Messages[^1].Content);
        Assert.Equal(0, h.VisionCache.CountCache(null, null));
    }
}
