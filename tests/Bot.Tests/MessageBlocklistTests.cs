using System.Text.Json.Nodes;
using Xunit;

namespace Bot.Tests;

/// <summary>
/// 入站屏蔽词（blocked_keywords）：消息里包含任意一项就整条丢弃，
/// 不建档、不进 message 表 / Recent / Pending / Unseen，也不能触发一次模型调用。
/// </summary>
public sealed class MessageBlocklistTests
{
    private static Harness WithBlocked(params string[] words) =>
        new(tweakParameters: p => p["blocked_keywords"] = new JsonArray(words.Select(w => (JsonNode)w!).ToArray()));

    [Fact]
    public async Task Blocked_message_is_dropped_before_any_buffer_or_model_call()
    {
        await using var h = WithBlocked("http");

        var reply = await h.TurnAsync("看这个 http://example.com");

        Assert.Null(reply);
        Assert.Empty(h.Model.Requests);
        Assert.Empty(h.Runtime.Snapshot());
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM session"));
        Assert.Empty(h.Identity.ListActive());
    }

    [Fact]
    public async Task Message_without_blocked_word_still_goes_through()
    {
        await using var h = WithBlocked("http", "签到");

        var reply = await h.TurnAsync("在吗");

        Assert.NotNull(reply);
        Assert.Single(h.Model.Requests);
        Assert.Equal(1, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
    }

    [Fact]
    public async Task Empty_blocklist_disables_the_filter()
    {
        await using var h = new Harness();

        var reply = await h.TurnAsync("看这个 http://example.com");

        Assert.NotNull(reply);
        Assert.Single(h.Model.Requests);
    }

    [Fact]
    public async Task English_match_ignores_case()
    {
        await using var h = WithBlocked("http");

        var reply = await h.TurnAsync("HTTP://EXAMPLE.COM");

        Assert.Null(reply);
        Assert.Empty(h.Model.Requests);
        Assert.Equal(0, h.Db.ScalarLong("SELECT COUNT(*) FROM message"));
    }

    [Fact]
    public async Task Comma_separated_string_value_is_accepted()
    {
        // settings.json 里手写成字符串也要能用：英文逗号、中文逗号都算分隔符。
        await using var h = new Harness(tweakParameters: p => p["blocked_keywords"] = "签到，http");

        var blocked = await h.TurnAsync("http://example.com");
        var blockedFullWidth = await h.TurnAsync("今天签到");

        Assert.Null(blocked);
        Assert.Null(blockedFullWidth);
        Assert.Empty(h.Model.Requests);
    }

    [Fact]
    public async Task Dropped_message_does_not_become_backfill_context_for_the_next_turn()
    {
        await using var h = WithBlocked("http");

        await h.TurnAsync("买 http 彩票");
        var reply = await h.TurnAsync("在吗");

        Assert.NotNull(reply);
        var request = h.Model.Requests.Single();
        var tail = request.Messages[^1].Content;
        Assert.Contains("在吗", tail);
        Assert.DoesNotContain("彩票", tail);
    }

    [Fact]
    public async Task Blocked_word_wins_over_name_command()
    {
        // 闸门在 `名字=XXX` 解析之前：被屏蔽的消息不执行指令，也不回一句。
        await using var h = WithBlocked("=");

        var reply = await h.TurnAsync("名字=大肥鱼");

        Assert.Null(reply);
        Assert.Empty(h.Adapter.Sent);
        Assert.Empty(h.Identity.ListActive());
    }

    [Fact]
    public async Task Chat_level_override_applies()
    {
        await using var h = new Harness();
        h.Config.UpdateChat(Harness.ChatId, chat => chat.Parameters["blocked_keywords"] = new JsonArray("签到"));

        var blocked = await h.TurnAsync("今天签到");
        var normal = await h.TurnAsync("在吗");

        Assert.Null(blocked);
        Assert.NotNull(normal);
        Assert.Single(h.Model.Requests);
    }
}
