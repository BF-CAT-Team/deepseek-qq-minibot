using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Bot.Core.Config;
using Bot.Core.Domain;
using Bot.Core.Llm;
using Bot.Core.Memory;
using Bot.Core.Runtime;
using Bot.Core.Search;
using Bot.Core.Text;
using Xunit;

namespace Bot.Tests;

public sealed class SearchToolTests
{
    private sealed class FakeWebSearchClient : IWebSearchClient
    {
        public Func<string, int, WebSearchResponse> Handler { get; set; } =
            (query, _) => WebSearchResponse.Fail("E_SEARCH_TEST", "未配置测试结果");

        public List<(string Query, int Count)> Calls { get; } = new();

        public Task<WebSearchResponse> SearchAsync(string query, int count, CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Calls.Add((query, count));
            }

            return Task.FromResult(Handler(query, count));
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Body { get; set; } = "{}";

        public Uri? LastUri { get; private set; }

        public string? LastAuthorization { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            LastAuthorization = request.Headers.Authorization?.ToString();
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
            };
        }
    }

    private static bool IsSummaryRequest(ChatCompletionRequest request) =>
        request.Messages.Count == 2
        && request.Messages[0].Role == "system"
        && request.Messages[0].Content.Contains("只负责总结搜索结果", StringComparison.Ordinal);

    private static WebSearchResponse OneResult(string title, string snippet) => new(
        true,
        new[]
        {
            new WebSearchItem(
                title,
                "https://weather.example/beijing",
                "天气网",
                snippet,
                string.Empty,
                "2026-12-29T08:00:00+08:00",
                3,
                2.5),
        },
        42);

    private static WebSearchResponse ManyResults(int count, string snippet) => new(
        true,
        Enumerable.Range(1, count)
            .Select(i => new WebSearchItem(
                $"测试新闻 {i}",
                $"https://example.com/{i}",
                "示例网",
                snippet,
                string.Empty,
                "2026-12-29T08:00:00+08:00",
                3,
                2.5))
            .ToArray(),
        42);

    [Fact]
    public void Web_search_parameters_have_expected_defaults_and_cache_behavior()
    {
        var enabled = ParamRegistry.Require("web_search_enabled");
        Assert.Equal(ParamType.Bool, enabled.Type);
        Assert.False(enabled.Default!.GetValue<bool>());
        Assert.True(enabled.BreaksCache);
        Assert.Equal("工具", enabled.Category);

        var maxCalls = ParamRegistry.Require("web_search_max_calls_per_turn");
        Assert.Equal(1, maxCalls.Default!.GetValue<int>());
        Assert.Equal(1, maxCalls.Min);
        Assert.Equal(10, maxCalls.Max);
        Assert.False(maxCalls.BreaksCache);

        var maxSessionCalls = ParamRegistry.Require("web_search_max_calls_per_session");
        Assert.Equal(10, maxSessionCalls.Default!.GetValue<int>());
        Assert.Equal(1, maxSessionCalls.Min);
        Assert.Equal(200, maxSessionCalls.Max);
        Assert.False(maxSessionCalls.BreaksCache);

        var maxResults = ParamRegistry.Require("web_search_max_results");
        Assert.Equal(3, maxResults.Default!.GetValue<int>());
        Assert.Equal(1, maxResults.Min);
        Assert.Equal(10, maxResults.Max);
        Assert.False(maxResults.BreaksCache);

        var summaryChars = ParamRegistry.Require("web_search_summary_max_chars");
        Assert.Equal(50, summaryChars.Default!.GetValue<int>());
        Assert.Equal(20, summaryChars.Min);
        Assert.Equal(500, summaryChars.Max);
        Assert.False(summaryChars.BreaksCache);

        var dateWords = ParamRegistry.Require("web_search_date_words");
        Assert.Equal(ParamType.StringList, dateWords.Type);
        Assert.False(dateWords.BreaksCache);
        var cfg = new EffectiveConfig(ConfigResolver.Resolve(Presets.Balanced, null, null));
        Assert.Equal(new[]
        {
            "今天=0", "今日=0", "最新=0", "实时=0", "昨天=-1", "昨日=-1", "前天=-2", "前日=-2",
            "大前天=-3", "明天=1", "明日=1", "后天=2", "大后天=3",
        }, cfg.WebSearchDateWords);
    }

    [Fact]
    public void Tool_section_is_generated_only_when_at_least_one_tool_is_enabled()
    {
        var assembler = new PromptAssembler(new TokenEstimator());
        var off = new EffectiveConfig(ConfigResolver.Resolve(Presets.Balanced, null, null));
        var on = new EffectiveConfig(ConfigResolver.Resolve(
            Presets.Balanced,
            new JsonObject { ["web_search_enabled"] = true },
            null));
        var persona = new PersonaSettings();

        var disabledPrefix = assembler.BuildPrefix("c1", off, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null);
        var enabledPrefix = assembler.BuildPrefix("c1", on, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null);
        var summaryPrefix = assembler.BuildPrefix("c1", on, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null, includeTools: false);

        Assert.DoesNotContain(ToolProtocol.SectionHeader, disabledPrefix.Text);
        Assert.Contains(ToolProtocol.SectionHeader, enabledPrefix.Text);
        Assert.Contains("搜索-<搜索词>", enabledPrefix.Text);
        Assert.DoesNotContain("一次回复最多调用一次", enabledPrefix.Text);
        Assert.DoesNotContain("搜索词不超过 100 字", enabledPrefix.Text);
        Assert.Contains("【联网搜索】摘要", enabledPrefix.Text);
        Assert.DoesNotContain(ToolProtocol.SectionHeader, summaryPrefix.Text);
    }

    [Fact]
    public void Prompt_preview_shows_tools_in_chat_prefix_but_not_in_summary_request()
    {
        var settings = new AppSettings
        {
            Preset = Presets.Balanced,
            Parameters = new JsonObject { ["web_search_enabled"] = true },
        };
        var config = new ConfigService(settings);
        var estimator = new TokenEstimator();
        var service = new PromptFrameworkService(config, new PromptAssembler(estimator), estimator);

        var framework = service.Build();

        Assert.Contains(ToolProtocol.SectionHeader, framework.ColdStart[0].Content);
        Assert.DoesNotContain(ToolProtocol.SectionHeader, framework.Summary[0].Content);
    }

    [Theory]
    [InlineData("搜索-北京明天天气", ToolMessageKind.Search, "北京明天天气")]
    [InlineData("  搜索- 北京 明天天气  ", ToolMessageKind.Search, "北京 明天天气")]
    [InlineData("```\n搜索-北京明天天气\n```", ToolMessageKind.Search, "北京明天天气")]
    [InlineData("好的，明天见。", ToolMessageKind.None, null)]
    [InlineData("搜索-", ToolMessageKind.Invalid, null)]
    [InlineData("搜索-北京明天天气\n顺便说一句", ToolMessageKind.Invalid, null)]
    [InlineData("我来搜索-北京明天天气", ToolMessageKind.Invalid, null)]
    [InlineData("搜索－北京明天天气", ToolMessageKind.Invalid, null)]
    public void Tool_protocol_parses_only_a_whole_single_line_call(string reply, ToolMessageKind kind, string? query)
    {
        var parsed = ToolProtocol.ParseAssistant(reply);

        Assert.Equal(kind, parsed.Kind);
        if (kind == ToolMessageKind.Search)
        {
            Assert.Equal(query, parsed.Query);
        }
    }

    [Fact]
    public void Tool_protocol_rejects_only_an_empty_query_and_has_no_local_length_cap()
    {
        Assert.Equal(ToolMessageKind.Invalid, ToolProtocol.ParseAssistant("搜索-").Kind);
        var query = new string('长', 250);
        var parsed = ToolProtocol.ParseAssistant("搜索-" + query);
        Assert.Equal(ToolMessageKind.Search, parsed.Kind);
        Assert.Equal(query, parsed.Query);
    }

    [Fact]
    public void Summary_user_message_contains_only_query_results_and_length_request()
    {
        var items = ManyResults(1, "北京明天晴，最高20℃。").Items;
        var message = ToolProtocol.BuildSummaryUserMessage("北京明天天气", items, 50);

        Assert.Contains("查询：北京明天天气", message);
        Assert.Contains("北京明天晴，最高20℃。", message);
        Assert.Contains("请总结以上内容，字数最多不能超过 50 字。", message);
        Assert.DoesNotContain("【工具集】", message);
        Assert.DoesNotContain("【消息】", message);
        Assert.DoesNotContain("回到用户上一条消息", message);
        Assert.DoesNotContain("自然接话", message);
        Assert.Equal("【消息】\n问题",
            ToolProtocol.StripInjectedBlock("【消息】\n问题\n【联网搜索】\n摘要"));
    }

    [Fact]
    public void Summary_is_hard_truncated_to_the_configured_character_limit()
    {
        var longSummary = new string('白', 60) + "。";
        var cut = ToolProtocol.TruncateSummary(longSummary, 50);

        Assert.True(cut.Length <= 50);
        Assert.NotEmpty(cut);
        Assert.Equal("短摘要", ToolProtocol.TruncateSummary(" 短摘要 ", 50));
    }

    [Fact]
    public async Task Search_runs_isolated_summary_subcall_then_injects_block_into_main_tail()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => OneResult("北京天气预报", "北京明天晴，最高20℃。"),
        };
        await using var h = new Harness(
            tweakParameters: p => p["web_search_enabled"] = true,
            webSearch: new WebSearchProvider(factory: _ => search));
        var mainStep = 0;
        h.Model.Reply = request =>
        {
            if (IsSummaryRequest(request))
            {
                return "北京明天晴，最高20℃。";
            }

            return ++mainStep switch
            {
                1 => "搜索-北京天气",
                2 => "北京明天晴。",
                _ => "好的。",
            };
        };

        var reply = await h.TurnAsync("你查一下北京明天天气");

        Assert.Equal("北京明天晴。", reply);
        Assert.Single(search.Calls);
        Assert.Equal("北京天气", search.Calls[0].Query);
        Assert.Equal(3, search.Calls[0].Count);
        Assert.Equal(3, h.Model.Requests.Count);

        var mainFirst = h.Model.Requests[0].Messages;
        var summaryRequest = h.Model.Requests[1];
        var mainFinal = h.Model.Requests[2].Messages;

        Assert.Equal(2, summaryRequest.Messages.Count);
        Assert.Equal("system", summaryRequest.Messages[0].Role);
        Assert.Equal("user", summaryRequest.Messages[1].Role);
        Assert.Contains("只负责总结搜索结果", summaryRequest.Messages[0].Content);
        Assert.DoesNotContain("【工具集】", summaryRequest.Messages[0].Content);
        Assert.DoesNotContain("【人设】", summaryRequest.Messages[0].Content);
        Assert.Contains("查询：北京天气", summaryRequest.Messages[1].Content);
        Assert.Contains("北京明天晴，最高20℃。", summaryRequest.Messages[1].Content);
        Assert.Contains("请总结以上内容，字数最多不能超过 50 字。", summaryRequest.Messages[1].Content);

        Assert.Equal(mainFirst.Count, mainFinal.Count);
        Assert.Equal(mainFirst.Count - 1, mainFinal.Count - 1);
        var finalTail = mainFinal[^1];
        Assert.Equal("user", finalTail.Role);
        Assert.Contains("【消息】", finalTail.Content);
        Assert.Contains("你查一下北京明天天气", finalTail.Content);
        Assert.Contains("【联网搜索】\n北京明天晴，最高20℃。", finalTail.Content);
        Assert.DoesNotContain("北京天气预报", finalTail.Content);
        Assert.DoesNotContain("请总结以上内容", finalTail.Content);
        Assert.DoesNotContain(mainFinal, m => m.Role != "system"
                                                   && m.Content.Contains("搜索-北京天气"));

        var trace = new ToolTraceStore(h.Db).RecentSearchCalls().Single();
        Assert.Equal("success", trace.Status);
        Assert.Equal("北京天气", trace.Query);
        Assert.Equal(1, trace.ResultCount);
        Assert.Contains("北京明天晴，最高20℃。", trace.ResultsJson);
        Assert.Contains("查询：北京天气", trace.ResultBlock);
        Assert.Contains("请总结以上内容，字数最多不能超过 50 字。", trace.ResultBlock);
        Assert.Equal("北京明天晴，最高20℃。", trace.SummaryText);
        Assert.Contains("只负责总结搜索结果", trace.SummaryPrompt);
        Assert.Equal("【联网搜索】\n北京明天晴，最高20℃。", trace.InjectedBlock);
        Assert.Contains("北京明天晴，最高20℃。", trace.InjectedBlock);
        Assert.Equal("搜索-北京天气", trace.Command);
        Assert.Equal("北京明天晴。", trace.FinalReply);

        var usage = JsonNode.Parse(trace.UsageJson!)!;
        Assert.Equal(1200, usage["decision"]!["promptTokens"]!.GetValue<int>());
        Assert.Equal(1200, usage["summary"]!["promptTokens"]!.GetValue<int>());
        Assert.Equal(1200, usage["final"]!["promptTokens"]!.GetValue<int>());
        Assert.Equal(24, usage["summary"]!["completionTokens"]!.GetValue<int>());
        Assert.Equal(3, usage["searchCount"]!.GetValue<int>());
        Assert.Equal(50, usage["summaryMaxChars"]!.GetValue<int>());
        Assert.True(usage["injectedTokens"]!.GetValue<int>() > 0);

        var chatRequest = h.ChatRequests.Single();
        Assert.Equal(3600, chatRequest.PromptTokens);
        Assert.Equal(3000, chatRequest.CacheHitTokens);
        Assert.Equal(600, chatRequest.CacheMissTokens);
        Assert.Equal(72, chatRequest.CompletionTokens);

        var view = new SessionInspector(h.Db, h.Sessions, h.Logs, h.Estimator).FindLatest(Harness.ChatId);
        Assert.NotNull(view);
        Assert.True(view!.HasToolSection);
        Assert.Contains("【联网搜索】\n北京明天晴，最高20℃。", view.Turns[0].Content);
        Assert.Equal("北京明天晴。", view.Turns[1].Content);
        Assert.DoesNotContain("北京天气预报", view.Turns[0].Content);
        var sessionTrace = Assert.Single(view.ToolCalls);
        Assert.Equal("搜索-北京天气", sessionTrace.Command);
        Assert.Equal("北京明天晴。", sessionTrace.FinalReply);

        // 下一轮：摘要块随本轮用户消息进入历史；原始结果和工具指令都不进入主历史。
        var next = await h.TurnAsync("谢谢");
        Assert.Equal("好的。", next);
        var nextRequest = h.Model.Requests[^1].Messages.Where(m => m.Role != "system").ToArray();
        Assert.Contains(nextRequest, m => m.Role == "user" && m.Content.Contains("【联网搜索】\n北京明天晴，最高20℃。"));
        Assert.DoesNotContain(nextRequest, m => m.Role == "assistant" && m.Content == "搜索-北京天气");
        Assert.DoesNotContain(nextRequest, m => m.Content.Contains("北京天气预报"));
    }

    [Fact]
    public async Task Search_and_summary_parameters_control_api_count_and_summary_length()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => ManyResults(3, "北京明天晴，最高20℃。"),
        };
        await using var h = new Harness(
            tweakParameters: p =>
            {
                p["web_search_enabled"] = true;
                p["web_search_max_results"] = 2;
                p["web_search_summary_max_chars"] = 20;
            },
            webSearch: new WebSearchProvider(factory: _ => search));
        var mainStep = 0;
        const string longSummary = "北京明天晴，最高气温二十摄氏度，适合出门走走。";
        h.Model.Reply = request =>
        {
            if (IsSummaryRequest(request))
            {
                return longSummary;
            }

            return ++mainStep switch
            {
                1 => "搜索-北京明天天气",
                _ => "北京明天晴。",
            };
        };

        var reply = await h.TurnAsync("你查一下北京明天天气");

        Assert.Equal("北京明天晴。", reply);
        Assert.Equal(2, search.Calls[0].Count);
        var trace = new ToolTraceStore(h.Db).RecentSearchCalls().Single();
        Assert.Equal(2, trace.ResultCount);
        Assert.InRange(trace.SummaryText.Length, 1, 20);
        Assert.True(longSummary.Length > 20);
        Assert.Equal(trace.SummaryText, ToolProtocol.TruncateSummary(longSummary, 20));
        Assert.Contains("请总结以上内容，字数最多不能超过 20 字。", h.Model.Requests[1].Messages[1].Content);
        Assert.Contains("【联网搜索】\n" + trace.SummaryText, h.Model.Requests[2].Messages[^1].Content);
    }

    [Fact]
    public async Task Max_calls_per_turn_allows_multiple_search_summary_injections_before_final_reply()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => OneResult("天气搜索结果", "明天北京晴，上海雨。"),
        };
        await using var h = new Harness(
            tweakParameters: p =>
            {
                p["web_search_enabled"] = true;
                p["web_search_max_calls_per_turn"] = 2;
            },
            webSearch: new WebSearchProvider(factory: _ => search));
        var mainStep = 0;
        var summaryStep = 0;
        h.Model.Reply = request =>
        {
            if (IsSummaryRequest(request))
            {
                return ++summaryStep == 1 ? "北京明天晴。" : "上海明天雨。";
            }

            return ++mainStep switch
            {
                1 => "搜索-北京天气",
                2 => "搜索-上海天气",
                _ => "北京晴，上海记得带伞。",
            };
        };

        var reply = await h.TurnAsync("查一下北京和上海明天的天气");

        Assert.Equal("北京晴，上海记得带伞。", reply);
        Assert.Equal(2, search.Calls.Count);
        Assert.Equal(new[] { "北京天气", "上海天气" }, search.Calls.Select(c => c.Query).ToArray());
        Assert.Equal(5, h.Model.Requests.Count);
        Assert.Equal(2, h.Model.Requests.Count(IsSummaryRequest));

        var thirdMain = h.Model.Requests[4].Messages[^1].Content;
        Assert.Contains("【联网搜索】\n北京明天晴。", thirdMain);
        Assert.Contains("【联网搜索】\n上海明天雨。", thirdMain);

        var traces = new ToolTraceStore(h.Db).RecentSearchCalls().OrderBy(r => r.Attempt).ToArray();
        Assert.Equal(2, traces.Length);
        Assert.Equal(1, traces[0].Attempt);
        Assert.Equal(2, traces[1].Attempt);
        Assert.Equal("北京天气", traces[0].Query);
        Assert.Equal("上海天气", traces[1].Query);
        Assert.Equal("", traces[0].FinalReply);
        Assert.Equal("北京晴，上海记得带伞。", traces[1].FinalReply);
        Assert.Contains("【联网搜索】\n北京明天晴。", traces[0].InjectedBlock);
        Assert.Contains("【联网搜索】\n上海明天雨。", traces[1].InjectedBlock);
        var firstUsage = JsonNode.Parse(traces[0].UsageJson!)!;
        var secondUsage = JsonNode.Parse(traces[1].UsageJson!)!;
        Assert.Null(firstUsage["final"]);
        Assert.NotNull(secondUsage["decision"]);
        Assert.NotNull(secondUsage["final"]);

        var chatRequest = h.ChatRequests.Single();
        Assert.Equal(6000, chatRequest.PromptTokens);
        Assert.Equal(5000, chatRequest.CacheHitTokens);
        Assert.Equal(1000, chatRequest.CacheMissTokens);
        Assert.Equal(120, chatRequest.CompletionTokens);

        var view = new SessionInspector(h.Db, h.Sessions, h.Logs, h.Estimator).FindLatest(Harness.ChatId);
        Assert.NotNull(view);
        Assert.Contains("【联网搜索】\n北京明天晴。", view!.Turns[0].Content);
        Assert.Contains("【联网搜索】\n上海明天雨。", view.Turns[0].Content);
        Assert.Equal("北京晴，上海记得带伞。", view.Turns[1].Content);
        Assert.Equal(2, view.ToolCalls.Count);
    }

    [Fact]
    public async Task Recency_words_in_query_are_replaced_with_local_date_before_search_and_summary()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => OneResult("白银价格", "现货白银约48美元/盎司。"),
        };
        await using var h = new Harness(
            tweakParameters: p => p["web_search_enabled"] = true,
            webSearch: new WebSearchProvider(factory: _ => search));
        var mainStep = 0;
        h.Model.Reply = request =>
        {
            if (IsSummaryRequest(request))
            {
                return "白银约48美元/盎司。";
            }

            return ++mainStep switch
            {
                1 => "搜索-白银今天今日实时最新价格",
                _ => "白银现在大概48美元/盎司。",
            };
        };

        var reply = await h.TurnAsync("查一下白银今天今日实时最新价格");

        var date = h.Clock.UtcNow.ToLocalTime().ToString("yyyy-MM-dd");
        var expectedQuery = $"白银{date}价格";
        Assert.Equal("白银现在大概48美元/盎司。", reply);
        Assert.Equal(expectedQuery, search.Calls.Single().Query);
        Assert.Contains("查询：" + expectedQuery, h.Model.Requests[1].Messages[1].Content);

        var trace = new ToolTraceStore(h.Db).RecentSearchCalls().Single();
        Assert.Equal("搜索-白银今天今日实时最新价格", trace.Command);
        Assert.Equal(expectedQuery, trace.Query);
        Assert.Contains("【联网搜索】\n白银约48美元/盎司。", h.Model.Requests[2].Messages[^1].Content);
    }

    [Fact]
    public void Date_replacement_words_are_configurable_and_multiple_hits_keep_one_date()
    {
        var now = new DateTimeOffset(2026, 12, 29, 1, 0, 0, TimeSpan.FromHours(8));
        var date = now.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var allWords = new[] { "最新", "实时", "今日", "今天" };

        Assert.Equal($"{date}白银价格",
            ToolProtocol.ReplaceRecencyWordsWithDate("今天白银最新实时价格", now, allWords));
        Assert.Equal($"白银 {date} 价格",
            ToolProtocol.ReplaceRecencyWordsWithDate("白银 最新 实时 今日 今天 价格", now, allWords));
        Assert.Equal("今日白银" + date + "价格",
            ToolProtocol.ReplaceRecencyWordsWithDate("今日白银最新价格", now, new[] { "最新" }));
        Assert.Equal("白银价格",
            ToolProtocol.ReplaceRecencyWordsWithDate("白银价格", now, allWords));
        Assert.Equal("白银最新价格",
            ToolProtocol.ReplaceRecencyWordsWithDate("白银最新价格", now, Array.Empty<string>()));
    }

    [Fact]
    public async Task Search_query_with_yesterday_is_replaced_using_default_date_words()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => OneResult("白银价格", "现货白银约48美元/盎司。"),
        };
        await using var h = new Harness(
            tweakParameters: p => p["web_search_enabled"] = true,
            webSearch: new WebSearchProvider(factory: _ => search));
        var mainStep = 0;
        h.Model.Reply = request =>
        {
            if (IsSummaryRequest(request))
            {
                return "白银约48美元/盎司。";
            }

            return ++mainStep switch
            {
                1 => "搜索-昨天白银价格",
                _ => "昨天白银大概48美元/盎司。",
            };
        };

        await h.TurnAsync("查一下昨天白银价格");

        var yesterday = h.Clock.UtcNow.ToLocalTime().Date.AddDays(-1)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Equal($"{yesterday}白银价格", search.Calls.Single().Query);
    }

    [Fact]
    public void Relative_date_words_use_offset_days_from_local_today()
    {
        var now = new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.FromHours(8));
        var local = now.ToLocalTime().Date;
        string Day(int offset) => local.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var words = new[]
        {
            "今天=0", "今日", "昨天=-1", "昨日=-1", "前天=-2", "前日=-2", "大前天=-3",
            "明天=1", "明日=1", "后天=2", "大后天=3",
        };

        Assert.Equal($"{Day(-1)}北京天气",
            ToolProtocol.ReplaceRecencyWordsWithDate("昨天北京天气", now, words));
        Assert.Equal($"{Day(-2)}北京天气",
            ToolProtocol.ReplaceRecencyWordsWithDate("前天北京天气", now, words));
        Assert.Equal($"{Day(-3)}北京天气",
            ToolProtocol.ReplaceRecencyWordsWithDate("大前天北京天气", now, words));
        Assert.Equal($"{Day(-1)}和{Day(1)}天气",
            ToolProtocol.ReplaceRecencyWordsWithDate("昨天和明天天气", now, words));
        Assert.Equal($"{Day(2)}上海降温",
            ToolProtocol.ReplaceRecencyWordsWithDate("后天上海降温", now, words));
        Assert.Equal($"{Day(3)}上海降温",
            ToolProtocol.ReplaceRecencyWordsWithDate("大后天上海降温", now, words));
        Assert.Equal($"{Day(0)}白银价格",
            ToolProtocol.ReplaceRecencyWordsWithDate("今天白银价格", now, words));
        Assert.Equal($"{Day(-1)}和{Day(1)}新闻",
            ToolProtocol.ReplaceRecencyWordsWithDate("昨日和明日新闻", now, words));
        Assert.Equal($"{Day(-2)}新闻",
            ToolProtocol.ReplaceRecencyWordsWithDate("前日新闻", now, new[] { "前日＝-2" }));
        Assert.Equal($"{Day(-1)} 白银 价格",
            ToolProtocol.ReplaceRecencyWordsWithDate("昨天 昨日 白银 价格", now, words));
    }

    [Fact]
    public void Relative_date_words_roll_over_month_and_year_boundaries()
    {
        var newYear = new DateTimeOffset(2027, 1, 1, 0, 30, 0, TimeSpan.FromHours(8));
        var local = newYear.ToLocalTime().Date;
        string Day(int offset) => local.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var words = new[] { "昨天=-1", "前天=-2", "明天=1", "后天=2" };

        Assert.Equal($"跨年 {Day(-1)}",
            ToolProtocol.ReplaceRecencyWordsWithDate("跨年 昨天", newYear, words));
        Assert.Equal($"{Day(1)} 开盘",
            ToolProtocol.ReplaceRecencyWordsWithDate("明天 开盘", newYear, words));
        Assert.Equal($"{Day(-2)} 天气",
            ToolProtocol.ReplaceRecencyWordsWithDate("前天 天气", newYear, words));
    }

    [Fact]
    public void Invalid_date_word_entries_are_ignored_without_breaking_other_words()
    {
        var now = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.FromHours(8));
        var local = now.ToLocalTime().Date;
        string Day(int offset) => local.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        Assert.Equal("昨天北京天气",
            ToolProtocol.ReplaceRecencyWordsWithDate("昨天北京天气", now, new[] { "昨天=abc" }));
        Assert.Equal("昨天北京天气",
            ToolProtocol.ReplaceRecencyWordsWithDate("昨天北京天气", now, new[] { "=1" }));
        Assert.Equal($"{Day(-1)}北京天气",
            ToolProtocol.ReplaceRecencyWordsWithDate("昨天北京天气", now, new[] { "昨天=abc", "昨天=-1" }));
        Assert.False(ToolProtocol.TryParseDateWordEntry("昨天=abc", out _, out _));
        Assert.True(ToolProtocol.TryParseDateWordEntry("昨天=-1", out var word, out var offset));
        Assert.Equal("昨天", word);
        Assert.Equal(-1, offset);
    }

    [Fact]
    public async Task Search_failure_skips_summary_and_injects_failure_block_then_final_main_reply()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => WebSearchResponse.Fail("E_SEARCH_TIMEOUT", "搜索超时", 8000),
        };
        await using var h = new Harness(
            tweakParameters: p => p["web_search_enabled"] = true,
            webSearch: new WebSearchProvider(factory: _ => search));
        var step = 0;
        h.Model.Reply = _ => ++step switch
        {
            1 => "搜索-北京明天天气",
            _ => "这次没查到可靠信息。",
        };

        var reply = await h.TurnAsync("你查一下北京明天天气");

        Assert.Equal("这次没查到可靠信息。", reply);
        Assert.Single(search.Calls);
        Assert.Equal(2, h.Model.Requests.Count);
        var trace = new ToolTraceStore(h.Db).RecentSearchCalls().Single();
        Assert.Equal("failed", trace.Status);
        Assert.Equal("E_SEARCH_TIMEOUT", trace.ErrorCode);
        Assert.Equal("", trace.SummaryText);
        Assert.Equal("", trace.ResultBlock);
        Assert.Contains("未获取到可靠结果", trace.InjectedBlock);
        Assert.Equal("这次没查到可靠信息。", trace.FinalReply);
        Assert.Contains("【联网搜索】\n未获取到可靠结果。", h.Model.Requests[1].Messages[^1].Content);
    }

    [Fact]
    public async Task Summary_failure_injects_failure_block_and_still_lets_main_model_answer()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => OneResult("北京天气预报", "北京明天晴，最高20℃。"),
        };
        await using var h = new Harness(
            tweakParameters: p => p["web_search_enabled"] = true,
            webSearch: new WebSearchProvider(factory: _ => search));
        var mainStep = 0;
        h.Model.ResultOverride = request => IsSummaryRequest(request)
            ? new LlmResult(false, null, new LlmUsage(1200, 900, 300, 0), 50, "E_TIMEOUT", "总结超时")
            : null;
        h.Model.Reply = _ => ++mainStep switch
        {
            1 => "搜索-北京明天天气",
            _ => "没查到可靠信息，回头再帮你看看。",
        };

        var reply = await h.TurnAsync("你查一下北京明天天气");

        Assert.Equal("没查到可靠信息，回头再帮你看看。", reply);
        Assert.Equal(3, h.Model.Requests.Count);
        Assert.Equal(2, h.Model.Requests[2].Messages.Count);
        Assert.Contains("【联网搜索】\n未获取到可靠结果。", h.Model.Requests[2].Messages[^1].Content);
        var trace = new ToolTraceStore(h.Db).RecentSearchCalls().Single();
        Assert.Equal("summary_failed", trace.Status);
        Assert.Equal("E_TIMEOUT", trace.ErrorCode);
        Assert.Equal("", trace.SummaryText);
        Assert.Contains("只负责总结搜索结果", trace.SummaryPrompt);
        Assert.Contains("北京明天晴，最高20℃。", trace.ResultBlock);
        Assert.Contains("未获取到可靠结果", trace.InjectedBlock);
        Assert.Equal("没查到可靠信息，回头再帮你看看。", trace.FinalReply);
        var usage = JsonNode.Parse(trace.UsageJson!)!;
        Assert.Equal(0, usage["summary"]!["completionTokens"]!.GetValue<int>());
        Assert.NotNull(usage["final"]);
    }

    [Fact]
    public async Task Malformed_tool_marker_is_never_sent_to_qq_and_does_not_search()
    {
        var search = new FakeWebSearchClient();
        await using var h = new Harness(
            tweakParameters: p => p["web_search_enabled"] = true,
            webSearch: new WebSearchProvider(factory: _ => search));
        h.Model.Reply = _ => "我来搜索-北京明天天气";

        var reply = await h.TurnAsync("你查一下北京明天天气");

        Assert.Null(reply);
        Assert.Empty(search.Calls);
        Assert.Single(h.Model.Requests);
        Assert.Equal("E_TOOL_PROTOCOL", h.ChatRequests.Single().ErrorCode);
    }

    [Fact]
    public async Task Tool_enabled_turn_that_does_not_search_creates_no_tool_record()
    {
        var search = new FakeWebSearchClient();
        await using var h = new Harness(
            tweakParameters: p => p["web_search_enabled"] = true,
            webSearch: new WebSearchProvider(factory: _ => search));
        h.Model.Reply = _ => "好啊。";

        var reply = await h.TurnAsync("在吗");

        Assert.Equal("好啊。", reply);
        Assert.Empty(search.Calls);
        var store = new ToolTraceStore(h.Db);
        Assert.Empty(store.RecentSearchCalls());
        var view = new SessionInspector(h.Db, h.Sessions, h.Logs, h.Estimator).FindLatest(Harness.ChatId);
        Assert.NotNull(view);
        Assert.True(view!.HasToolSection);
        Assert.Empty(view.ToolCalls);
        Assert.Empty(store.BySession(view.SessionId));
    }

    [Fact]
    public async Task Repeated_tool_marker_after_injection_is_dropped_and_search_runs_once()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => OneResult("北京天气预报", "北京明天晴。"),
        };
        await using var h = new Harness(
            tweakParameters: p => p["web_search_enabled"] = true,
            webSearch: new WebSearchProvider(factory: _ => search));
        var mainStep = 0;
        h.Model.Reply = request =>
        {
            if (IsSummaryRequest(request))
            {
                return "北京明天晴。";
            }

            return ++mainStep switch
            {
                1 => "搜索-北京明天天气",
                _ => "搜索-上海明天天气",
            };
        };

        var reply = await h.TurnAsync("你查一下北京明天天气");

        Assert.Null(reply);
        Assert.Single(search.Calls);
        Assert.Equal(3, h.Model.Requests.Count);
        Assert.Equal("E_SEARCH_LIMIT", h.ChatRequests.Single().ErrorCode);
    }

    [Fact]
    public async Task Session_search_limit_is_cumulative_across_replies_and_blocks_further_searches()
    {
        var search = new FakeWebSearchClient
        {
            Handler = (_, _) => OneResult("天气搜索结果", "北京明天晴。"),
        };
        await using var h = new Harness(
            tweakParameters: p =>
            {
                p["web_search_enabled"] = true;
                p["web_search_max_calls_per_turn"] = 3;
                p["web_search_max_calls_per_session"] = 1;
            },
            webSearch: new WebSearchProvider(factory: _ => search));
        var mainStep = 0;
        h.Model.Reply = request =>
        {
            if (IsSummaryRequest(request))
            {
                return "北京明天晴。";
            }

            return ++mainStep switch
            {
                1 => "搜索-北京天气",
                2 => "北京明天晴。",
                3 => "搜索-上海天气",
                _ => "不该走到这里。",
            };
        };

        var first = await h.TurnAsync("你查一下北京明天天气");
        Assert.Equal("北京明天晴。", first);
        Assert.Single(search.Calls);

        var second = await h.TurnAsync("再查一下上海明天天气");
        Assert.Null(second);
        Assert.Single(search.Calls);
        Assert.Equal(4, h.Model.Requests.Count);

        var requests = h.ChatRequests;
        Assert.Equal(2, requests.Count);
        Assert.Equal("E_SEARCH_LIMIT", requests[^1].ErrorCode);
        var view = new SessionInspector(h.Db, h.Sessions, h.Logs, h.Estimator).FindLatest(Harness.ChatId);
        Assert.NotNull(view);
        Assert.Equal(2, view!.ToolCalls.Count);
        Assert.Equal("limit_exceeded", view.ToolCalls[^1].Status);
        Assert.Equal("上海天气", view.ToolCalls[^1].Query);
        Assert.Equal("", view.ToolCalls[^1].FinalReply);
    }

    [Fact]
    public async Task Disabled_tool_does_not_intercept_or_search()
    {
        var search = new FakeWebSearchClient();
        await using var h = new Harness(webSearch: new WebSearchProvider(factory: _ => search));
        h.Model.Reply = _ => "北京明天晴。";

        var reply = await h.TurnAsync("你查一下北京明天天气");

        Assert.Equal("北京明天晴。", reply);
        Assert.Empty(search.Calls);
        Assert.Single(h.Model.Requests);
        Assert.DoesNotContain(ToolProtocol.SectionHeader, h.Model.Requests[0].Messages[0].Content);
    }

    [Fact]
    public void Old_tool_trace_table_gets_new_columns_and_old_rows_stay_readable()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "bot.db");
        try
        {
            var db = new Db(path);
            db.Initialize();
            db.Exec("DROP TABLE tool_trace");
            db.Exec("""
                CREATE TABLE tool_trace (
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  session_id TEXT NOT NULL,
                  chat_id TEXT NOT NULL,
                  seq INTEGER NOT NULL,
                  tool TEXT NOT NULL DEFAULT '',
                  status TEXT NOT NULL,
                  command TEXT NOT NULL DEFAULT '',
                  query TEXT NOT NULL DEFAULT '',
                  error_code TEXT,
                  error_message TEXT,
                  result_count INTEGER NOT NULL DEFAULT 0,
                  search_latency_ms INTEGER,
                  results_json TEXT NOT NULL DEFAULT '[]',
                  result_block TEXT NOT NULL DEFAULT '',
                  final_reply TEXT NOT NULL DEFAULT '',
                  created_at INTEGER NOT NULL
                )
                """);
            db.Exec("""
                INSERT INTO tool_trace(session_id, chat_id, seq, tool, status, command, query,
                                       result_count, results_json, result_block, final_reply, created_at)
                VALUES('old-session', 'old-chat', 1, 'web_search', 'success', '搜索-旧数据', '旧数据',
                       1, '[]', 'old block', 'old reply', 1)
                """);

            db.Initialize();

            Assert.True(db.HasColumn("tool_trace", "attempt"));
            Assert.True(db.HasColumn("tool_trace", "summary_prompt"));
            Assert.True(db.HasColumn("tool_trace", "summary_text"));
            Assert.True(db.HasColumn("tool_trace", "injected_block"));
            Assert.True(db.HasColumn("tool_trace", "usage_json"));
            var row = new ToolTraceStore(db).RecentSearchCalls().Single();
            Assert.Equal("old block", row.ResultBlock);
            Assert.Equal("old reply", row.FinalReply);
            Assert.Equal("", row.SummaryPrompt);
            Assert.Equal("", row.SummaryText);
            Assert.Equal("", row.InjectedBlock);
            Assert.Null(row.UsageJson);
            db.Dispose();
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // 临时目录清理失败可忽略
            }
        }
    }

    [Fact]
    public async Task Search_api_client_uses_same_key_and_parses_structured_results()
    {
        var handler = new StubHandler
        {
            Body = """
                {
                  "type": "text",
                  "results": [
                    {
                      "rerank_score": 2.4,
                      "title": "DeepSeek V4 发布",
                      "url": "https://example.com/v4",
                      "snippet": "V4 已上线。",
                      "summary": "更长的摘要",
                      "content": "",
                      "site_name": "示例新闻",
                      "date": "2026-12-28T08:00:00+08:00",
                      "authority": 3
                    }
                  ]
                }
                """,
        };
        using var client = new DeepSeekWebSearchClient(
            new LlmSettings { BaseUrl = "https://api.deepseek.com", ApiKey = "sk-test" },
            new HttpClient(handler));

        var response = await client.SearchAsync("DeepSeek V4", 3, CancellationToken.None);

        Assert.True(response.Ok);
        var item = Assert.Single(response.Items);
        Assert.Equal("DeepSeek V4 发布", item.Title);
        Assert.Equal("示例新闻", item.SiteName);
        Assert.Equal("V4 已上线。", item.Snippet);
        Assert.Equal("https://api.deepseek.com/v1/tools/search", handler.LastUri!.ToString());
        Assert.Equal("Bearer sk-test", handler.LastAuthorization);
        Assert.Contains("\"query\":\"DeepSeek V4\"", handler.LastBody);
        Assert.Contains("\"count\":3", handler.LastBody);
        Assert.Contains("\"need_content\":false", handler.LastBody);
    }

    [Fact]
    public async Task Search_api_client_reports_billing_failure_without_throwing()
    {
        var handler = new StubHandler
        {
            Status = HttpStatusCode.PaymentRequired,
            Body = """{"error":{"message":"Insufficient Balance","type":"invalid_request_error"}}""",
        };
        using var client = new DeepSeekWebSearchClient(
            new LlmSettings { BaseUrl = "https://api.deepseek.com/", ApiKey = "sk-test" },
            new HttpClient(handler));

        var response = await client.SearchAsync("测试", 3, CancellationToken.None);

        Assert.False(response.Ok);
        Assert.Equal("E_SEARCH_BALANCE", response.ErrorCode);
        Assert.Contains("Insufficient Balance", response.ErrorMessage);
    }
}
