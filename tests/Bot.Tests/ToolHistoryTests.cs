using Bot.Core.Runtime;
using Bot.Core.Search;
using Xunit;

namespace Bot.Tests;

/// <summary>网页「工具 → 联网搜索 → 最近联网搜索」的分页与清除历史。</summary>
public sealed class ToolHistoryTests
{
    private static ToolTraceEntry Entry(string query, string status = "success", string sessionId = "s1",
        int seq = 1, long createdAt = 0) => new(
        SessionId: sessionId,
        ChatId: "c1",
        Seq: seq,
        Attempt: 1,
        Tool: "web_search",
        Status: status,
        Command: "搜索-" + query,
        Query: query,
        ErrorCode: null,
        ErrorMessage: null,
        ResultCount: 1,
        SearchLatencyMs: 10,
        Results: Array.Empty<WebSearchItem>(),
        ResultBlock: "",
        SummaryPrompt: "",
        SummaryText: "",
        InjectedBlock: "",
        UsageJson: null,
        FinalReply: "",
        CreatedAt: createdAt);

    [Fact]
    public async Task Search_history_paginates_newest_first_and_ignores_non_search_rows()
    {
        await using var h = new Harness();
        var store = new ToolTraceStore(h.Db);

        for (var i = 0; i < 25; i++)
        {
            store.Record(Entry($"q{i}", createdAt: 1000 + i, seq: i + 1));
        }

        // 非搜索状态不计入搜索历史。
        store.Record(Entry("bad", status: "invalid", seq: 30));
        store.Record(Entry("idle", status: "not_called", seq: 31));
        store.Record(Entry("limit", status: "limit_exceeded", seq: 32));

        Assert.Equal(25, store.CountSearchHistory());

        var page1 = store.SearchHistoryPage(0, 10);
        var page2 = store.SearchHistoryPage(10, 10);
        var page3 = store.SearchHistoryPage(20, 10);

        Assert.Equal(10, page1.Count);
        Assert.Equal(10, page2.Count);
        Assert.Equal(5, page3.Count);
        Assert.Equal(Enumerable.Range(15, 10).Reverse().Select(i => $"q{i}"), page1.Select(r => r.Query));
        Assert.Equal(Enumerable.Range(5, 10).Reverse().Select(i => $"q{i}"), page2.Select(r => r.Query));
        Assert.Equal(Enumerable.Range(0, 5).Reverse().Select(i => $"q{i}"), page3.Select(r => r.Query));

        var recent = store.RecentSearchCalls();
        Assert.Equal(20, recent.Count);
        Assert.Equal("q24", recent[0].Query);
        Assert.Equal("q5", recent[^1].Query);
    }

    [Fact]
    public async Task Clearing_search_history_hides_display_but_keeps_usage_and_session_counts()
    {
        await using var h = new Harness();
        var store = new ToolTraceStore(h.Db);

        store.Record(Entry("q1", "success", seq: 1));
        store.Record(Entry("q2", "empty", seq: 2));
        store.Record(Entry("q3", "failed", seq: 3));
        store.Record(Entry("q4", "summary_failed", seq: 4));
        store.Record(Entry("bad", "invalid", seq: 5));
        store.Record(Entry("idle", "not_called", seq: 6));

        Assert.Equal(4, store.CountSearchHistory());
        Assert.Equal(5, store.BySession("s1").Count); // 4 条搜索 + 1 条格式错误；not_called 不展示
        Assert.Equal(4, store.CountSearchCalls("s1"));
        Assert.Equal(4, store.ListSearchUsageRows().Count);

        var removed = store.ClearSearchHistory();

        Assert.Equal(4, removed);
        Assert.Equal(0, store.CountSearchHistory());
        Assert.Empty(store.RecentSearchCalls());
        Assert.Empty(store.SearchHistoryPage(0, 10));
        Assert.Equal("invalid", store.BySession("s1").Single().Status);

        // 底层用量与每会话搜索次数继续保留，供 #统计 与搜索次数上限使用。
        Assert.Equal(4, store.CountSearchCalls("s1"));
        Assert.Equal(4, store.ListSearchUsageRows().Count);
        Assert.Equal(0, store.ClearSearchHistory());

        // 清除之后的新搜索照常出现在历史里。
        store.Record(Entry("q5", "success", seq: 7));
        var newest = store.RecentSearchCalls().Single();
        Assert.Equal("q5", newest.Query);
        Assert.Equal(1, store.CountSearchHistory());
        Assert.Equal(5, store.CountSearchCalls("s1"));
    }
}
