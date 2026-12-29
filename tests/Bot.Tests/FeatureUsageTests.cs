using System.Globalization;
using Bot.Core.Runtime;
using Bot.Core.Vision;

namespace Bot.Tests;

public sealed class FeatureUsageTests
{
    [Fact]
    public void Search_usage_counts_only_extra_calls_and_search_api_fee()
    {
        var todayStart = At("2026-12-29T00:00:00+08:00");
        var peak = At("2026-12-29T10:00:00+08:00");
        var yesterdayOffPeak = At("2026-12-28T20:00:00+08:00");
        var rows = new[]
        {
            new SearchTraceUsageRow(peak, "success", 1, """
                {"decision":{"promptTokens":500,"cacheHitTokens":400,"cacheMissTokens":100,"completionTokens":50,"model":"deepseek-flash"},
                 "summary":{"promptTokens":1000000,"cacheHitTokens":0,"cacheMissTokens":1000000,"completionTokens":1000000,"model":"deepseek-flash"},
                 "final":{"promptTokens":1000000,"cacheHitTokens":1000000,"cacheMissTokens":0,"completionTokens":0,"model":"deepseek-flash"}}
                """),
            new SearchTraceUsageRow(yesterdayOffPeak, "empty", 2, """
                {"decision":{"promptTokens":1000000,"cacheHitTokens":0,"cacheMissTokens":1000000,"completionTokens":0,"model":"deepseek-flash"}}
                """),
            new SearchTraceUsageRow(peak, "failed", 1, null),
        };

        var estimate = SearchUsageEstimator.Estimate(rows, todayStart);

        Assert.Equal(2, estimate.Today.ExecutedSearches);
        Assert.Equal(1, estimate.Today.BillableSearches);
        Assert.Equal(1, estimate.Today.MissingUsageSearches);
        Assert.Equal(2_000_000, estimate.Today.PromptTokens);
        Assert.Equal(1_000_000, estimate.Today.CacheHitTokens);
        Assert.Equal(1_000_000, estimate.Today.CacheMissTokens);
        Assert.Equal(1_000_000, estimate.Today.CompletionTokens);
        Assert.Equal(10.04m, estimate.Today.PeakYuan);
        Assert.Equal(0m, estimate.Today.OffPeakYuan);
        Assert.Equal(0.005m, estimate.Today.SearchApiFeeYuan);
        Assert.Equal(10.045m, estimate.Today.TotalYuan);

        Assert.Equal(3, estimate.All.ExecutedSearches);
        Assert.Equal(2, estimate.All.BillableSearches);
        Assert.Equal(1, estimate.All.MissingUsageSearches);
        Assert.Equal(3_000_000, estimate.All.PromptTokens);
        Assert.Equal(1_000_000, estimate.All.CacheHitTokens);
        Assert.Equal(2_000_000, estimate.All.CacheMissTokens);
        Assert.Equal(1_000_000, estimate.All.CompletionTokens);
        Assert.Equal(10.04m, estimate.All.PeakYuan);
        Assert.Equal(1.00m, estimate.All.OffPeakYuan);
        Assert.Equal(0.01m, estimate.All.SearchApiFeeYuan);
        Assert.Equal(11.05m, estimate.All.TotalYuan);
    }

    [Fact]
    public void Vision_usage_splits_today_all_and_estimates_cost_without_cache_hit_detail()
    {
        var todayStart = At("2026-12-29T00:00:00+08:00");
        var rows = new[]
        {
            new VisionUsageRow(At("2026-12-29T13:00:00+08:00"), "ok", true, 1_000_000, 1_000_000,
                "deepseek-flash|low|30|v1-abc"),
            new VisionUsageRow(At("2026-12-29T10:00:00+08:00"), "ok", true, 1_000_000, 1_000_000,
                "deepseek-v4-pro|low|30|v1-abc"),
            new VisionUsageRow(At("2026-12-29T13:01:00+08:00"), "hit", false, 0, 0,
                "deepseek-flash|low|30|v1-abc"),
            new VisionUsageRow(At("2026-12-28T20:00:00+08:00"), "failed", true, 100, 100,
                "unknown-model|low|30|v1-abc"),
        };

        var estimate = VisionUsageEstimator.Estimate(rows, 7, todayStart);

        Assert.Equal(2, estimate.Today.Calls);
        Assert.Equal(1, estimate.Today.CacheHits);
        Assert.Equal(2_000_000, estimate.Today.PromptTokens);
        Assert.Equal(2_000_000, estimate.Today.CompletionTokens);
        Assert.Equal(36m, estimate.Today.PeakYuan);
        Assert.Equal(5m, estimate.Today.OffPeakYuan);
        Assert.Equal(0, estimate.Today.UnpricedCalls);

        Assert.Equal(3, estimate.All.Calls);
        Assert.Equal(1, estimate.All.CacheHits);
        Assert.Equal(2_000_100, estimate.All.PromptTokens);
        Assert.Equal(2_000_100, estimate.All.CompletionTokens);
        Assert.Equal(1, estimate.All.UnpricedCalls);
        Assert.Equal(7, estimate.CachedEntries);
    }

    private static long At(string time) =>
        DateTimeOffset.Parse(time, CultureInfo.InvariantCulture).ToUnixTimeSeconds();
}
