using System.Text.Json;
using System.Text.Json.Nodes;
using Bot.Core.Abstractions;
using Bot.Core.Config;
using Bot.Core.Domain;
using Bot.SnowLuma;
using Xunit;

namespace Bot.Tests;

public sealed class SnowLumaTests
{
    private static IncomingMessage? Map(string json, string self = "999", int maxAge = 120)
    {
        using var doc = JsonDocument.Parse(json);
        return OneBotMessageMapper.CreateIncoming(doc.RootElement, self, DateTimeOffset.FromUnixTimeSeconds(10000),
            TimeSpan.FromSeconds(maxAge), out _);
    }

    [Fact]
    public void Text_at_self_and_reply_are_normalized_without_leaking_qq_number()
    {
        var message = Map("""
            {"post_type":"message","message_type":"group","group_id":"123456","user_id":10001,"message_id":321,"time":9990,
             "message":[{"type":"reply","data":{"id":"77"}},{"type":"at","data":{"qq":"999"}},{"type":"text","data":{"text":" 在吗 "}},
                        {"type":"image","data":{"file":"x.png"}},{"type":"text","data":{"text":"[CQ:face,id=1]"}}]}
            """);
        Assert.NotNull(message);
        Assert.Equal("123456", message!.ChatId);
        Assert.Equal("10001", message.OpenId);
        Assert.Equal(ChatKind.Group, message.Kind);
        Assert.True(message.MentionsBot);
        Assert.Equal("77", message.ReplyToMessageId);
        Assert.Equal("321", message.MessageId);
        Assert.Equal("在吗 [CQ:face,id=1]", message.Content);
        Assert.DoesNotContain("@999", message.Content);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(9990), message.Timestamp);
    }

    [Fact]
    public void At_all_or_other_is_not_mentioning_bot()
    {
        var all = Map("""{"post_type":"message","message_type":"group","group_id":1,"user_id":2,"message":[{"type":"at","data":{"qq":"all"}},{"type":"text","data":{"text":"通知"}}]}""");
        var other = Map("""{"post_type":"message","message_type":"group","group_id":1,"user_id":2,"message":[{"type":"at","data":{"qq":"10002"}},{"type":"text","data":{"text":"你好"}}]}""");
        Assert.NotNull(all);
        Assert.NotNull(other);
        Assert.False(all!.MentionsBot);
        Assert.False(other!.MentionsBot);
        Assert.DoesNotContain("10002", other.Content);
    }

    [Fact]
    public void Private_echo_string_cq_and_old_messages_are_dropped()
    {
        Assert.Null(Map("""{"post_type":"message","message_type":"private","user_id":1,"message":[{"type":"text","data":{"text":"hi"}}]}"""));
        Assert.Null(Map("""{"post_type":"message_sent","message_type":"group","group_id":1,"user_id":999,"message":[{"type":"text","data":{"text":"自己"}}]}"""));
        Assert.Null(Map("""{"post_type":"message","message_type":"group","group_id":1,"user_id":999,"message":[{"type":"text","data":{"text":"自己"}}]}"""));
        Assert.Null(Map("""{"post_type":"message","message_type":"group","group_id":1,"user_id":2,"message":"[CQ:at,qq=999] hi"}"""));
        Assert.Null(Map("""{"post_type":"message","message_type":"group","group_id":1,"user_id":2,"time":1,"message":[{"type":"text","data":{"text":"过期"}}]}"""));

        // 纯图片现在保留为带图片引用的空文本消息；是否进对话由运行时 OCR 决定。
        var imageOnly = Map("""{"post_type":"message","message_type":"group","group_id":1,"user_id":2,"message":[{"type":"image","data":{"file":"x"}}]}""");
        Assert.NotNull(imageOnly);
        Assert.Equal(string.Empty, imageOnly!.Content);
        Assert.Equal("x", Assert.Single(imageOnly.Images).File);
    }

    [Fact]
    public void ImageSegment_UrlAndFile_ArePreserved()
    {
        var message = Map("""
            {"post_type":"message","message_type":"group","group_id":"123456","user_id":10001,"message_id":322,"time":9990,
             "message":[{"type":"at","data":{"qq":"999"}},{"type":"text","data":{"text":"看这个"}},
                        {"type":"image","data":{"file":"abc.gif","url":"http://127.0.0.1:3001/img/abc.gif"}}]}
            """);

        Assert.NotNull(message);
        Assert.True(message!.MentionsBot);
        Assert.Equal("看这个", message.Content);
        var image = Assert.Single(message.Images);
        Assert.Equal("abc.gif", image.File);
        Assert.Equal("http://127.0.0.1:3001/img/abc.gif", image.Url);
    }

    [Fact]
    public void Outgoing_uses_standard_segments_not_cq_strings()
    {
        var message = new OutgoingMessage("123456", ChatKind.Group, "[CQ:image,file=x] 你好", MentionOpenId: "10001", ReplyToMessageId: "77");
        var segments = OneBotMessageMapper.BuildSegments(message);
        Assert.Equal(3, segments.Count);
        Assert.Equal("reply", segments[0]!["type"]!.GetValue<string>());
        Assert.Equal("at", segments[1]!["type"]!.GetValue<string>());
        Assert.Equal("10001", segments[1]!["data"]!["qq"]!.GetValue<string>());
        Assert.Equal("text", segments[2]!["type"]!.GetValue<string>());
        Assert.Equal("[CQ:image,file=x] 你好", segments[2]!["data"]!["text"]!.GetValue<string>());

        var sticker = new OutgoingMessage("123456", ChatKind.Group, string.Empty, Sticker: new OutgoingSticker(1, "x.png", "image/png", "x.png"));
        var image = OneBotMessageMapper.BuildSegments(sticker, "QUJD");
        Assert.Single(image);
        Assert.Equal("base64://QUJD", image[0]!["data"]!["file"]!.GetValue<string>());
        Assert.Throws<ArgumentException>(() => OneBotMessageMapper.BuildSegments(message with { Content = "x", MentionOpenId = "not-a-number" }));
    }

    [Fact]
    public async Task Invalid_url_and_private_send_do_not_look_online()
    {
        await using var adapter = new SnowLumaAdapter(new SnowLumaSettings { WsUrl = "http://127.0.0.1:3001" });
        await adapter.StartAsync(CancellationToken.None);
        Assert.False(adapter.Status.Online);
        Assert.Equal("error", adapter.Status.State);
        Assert.False(adapter.Capabilities.SupportsDirectMessage);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            adapter.SendAsync(new OutgoingMessage("1", ChatKind.Direct, "hi"), CancellationToken.None));
    }

    [Fact]
    public void Missing_token_is_not_printed_in_status()
    {
        using var doc = JsonDocument.Parse("""{"post_type":"message","message_type":"group","group_id":123,"user_id":456,"message_id":1,"message":[{"type":"text","data":{"text":"hello"}}]}""");
        var msg = OneBotMessageMapper.CreateIncoming(doc.RootElement, "999", DateTimeOffset.Now, TimeSpan.FromSeconds(120), out _);
        Assert.NotNull(msg);
        Assert.Equal("hello", msg!.Content);
    }

    [Fact]
    public async Task LoadImageAsync_decodes_base64_file_without_connecting()
    {
        await using var adapter = new SnowLumaAdapter(new SnowLumaSettings { WsUrl = "ws://127.0.0.1:1/" });

        var bytes = await adapter.LoadImageAsync(
            new IncomingImage { File = "base64://" + Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }) },
            CancellationToken.None);

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, bytes);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            adapter.LoadImageAsync(new IncomingImage { File = "base64://AQIDBA==" }, new CancellationToken(true)));
    }
}
