using System.Text.Json;
using Bot.Core.Vision;

namespace Bot.Core.Runtime;

/// <summary>联网搜索的额外消耗：搜索触发的总结/追加主对话调用 + Search API 按次费用。</summary>
public sealed record SearchUsageTotals(
    long PromptTokens,
    long CacheHitTokens,
    long CacheMissTokens,
    long CompletionTokens,
    decimal PeakYuan,
    decimal OffPeakYuan,
    decimal SearchApiFeeYuan,
    int ExecutedSearches,
    int BillableSearches,
    int MissingUsageSearches,
    int UnpricedStages)
{
    public long TotalTokens => PromptTokens + CompletionTokens;

    public decimal ModelYuan => PeakYuan + OffPeakYuan;

    public decimal TotalYuan => ModelYuan + SearchApiFeeYuan;
}

public sealed record SearchUsageEstimate(SearchUsageTotals Today, SearchUsageTotals All);

/// <summary>DS 识图的用量与费用（累计受识图日志保留上限 MaxLogRows 影响）。</summary>
public sealed record VisionUsageTotals(
    int Calls,
    int CacheHits,
    long PromptTokens,
    long CompletionTokens,
    decimal PeakYuan,
    decimal OffPeakYuan,
    int UnpricedCalls)
{
    public long TotalTokens => PromptTokens + CompletionTokens;

    public decimal TotalYuan => PeakYuan + OffPeakYuan;
}

public sealed record VisionUsageEstimate(
    VisionUsageTotals Today,
    VisionUsageTotals All,
    int CachedEntries);

public static class SearchUsageEstimator
{
    /// <summary>Search API 官方价：每 1,000 次成功请求 5 元。</summary>
    public const decimal SearchApiFeePerSuccessfulCall = 0.005m;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static SearchUsageEstimate Estimate(IReadOnlyList<SearchTraceUsageRow> rows, long todayStartUnix) =>
        new(
            Aggregate(rows.Where(r => r.CreatedAt >= todayStartUnix)),
            Aggregate(rows));

    private static SearchUsageTotals Aggregate(IEnumerable<SearchTraceUsageRow> rows)
    {
        long promptTokens = 0, cacheHitTokens = 0, cacheMissTokens = 0, completionTokens = 0;
        decimal peakYuan = 0, offPeakYuan = 0;
        int executed = 0, billable = 0, missingUsage = 0, unpricedStages = 0;

        foreach (var row in rows)
        {
            executed++;
            if (row.Status is "success" or "empty" or "summary_failed")
            {
                billable++;
            }

            if (string.IsNullOrWhiteSpace(row.UsageJson))
            {
                missingUsage++;
                continue;
            }

            ToolTraceUsage? usage;
            try
            {
                usage = JsonSerializer.Deserialize<ToolTraceUsage>(row.UsageJson, JsonOptions);
            }
            catch (JsonException)
            {
                missingUsage++;
                continue;
            }

            if (usage is null)
            {
                missingUsage++;
                continue;
            }

            // 第一次搜索的判定调用就是正常对话调用；只有后续搜索的判定和总结/追加主对话才是搜索带来的额外消耗。
            var stages = new List<ToolUsageStage>(3);
            if (usage.Summary is { } summary)
            {
                stages.Add(summary);
            }

            if (usage.Final is { } final)
            {
                stages.Add(final);
            }

            if (row.Attempt > 1 && usage.Decision is { } followUpDecision)
            {
                stages.Add(followUpDecision);
            }

            var peak = UsageCostEstimator.IsPeak(row.CreatedAt);
            foreach (var stage in stages)
            {
                promptTokens += stage.PromptTokens;
                cacheHitTokens += stage.CacheHitTokens;
                cacheMissTokens += stage.CacheMissTokens;
                completionTokens += stage.CompletionTokens;

                var rate = UsageCostEstimator.RateFor(stage.Model);
                if (rate is null)
                {
                    unpricedStages++;
                    continue;
                }

                var cost = UsageCostEstimator.TokenCost(rate, stage.CacheHitTokens, stage.CacheMissTokens,
                    stage.CompletionTokens, peak);
                if (peak)
                {
                    peakYuan += cost;
                }
                else
                {
                    offPeakYuan += cost;
                }
            }
        }

        return new SearchUsageTotals(
            promptTokens,
            cacheHitTokens,
            cacheMissTokens,
            completionTokens,
            peakYuan,
            offPeakYuan,
            billable * SearchApiFeePerSuccessfulCall,
            executed,
            billable,
            missingUsage,
            unpricedStages);
    }
}

public static class VisionUsageEstimator
{
    public static VisionUsageEstimate Estimate(IReadOnlyList<VisionUsageRow> rows, int cachedEntries,
        long todayStartUnix) =>
        new(
            Aggregate(rows.Where(r => r.CreatedAt >= todayStartUnix)),
            Aggregate(rows),
            cachedEntries);

    private static VisionUsageTotals Aggregate(IEnumerable<VisionUsageRow> rows)
    {
        int calls = 0, cacheHits = 0, unpricedCalls = 0;
        long promptTokens = 0, completionTokens = 0;
        decimal peakYuan = 0, offPeakYuan = 0;

        foreach (var row in rows)
        {
            if (row.Called)
            {
                calls++;
            }

            if (row.Result is "hit" or "shared")
            {
                cacheHits++;
            }

            promptTokens += row.PromptTokens;
            completionTokens += row.CompletionTokens;
            if (row.PromptTokens + row.CompletionTokens == 0)
            {
                continue;
            }

            var rate = UsageCostEstimator.RateFor(ModelFromProfile(row.Profile));
            if (rate is null)
            {
                unpricedCalls++;
                continue;
            }

            // 识图日志只记录了 prompt_tokens 总数，没有缓存命中拆分，这里按缓存未命中价估算。
            var peak = UsageCostEstimator.IsPeak(row.CreatedAt);
            var cost = UsageCostEstimator.TokenCost(rate, 0, row.PromptTokens, row.CompletionTokens, peak);
            if (peak)
            {
                peakYuan += cost;
            }
            else
            {
                offPeakYuan += cost;
            }
        }

        return new VisionUsageTotals(calls, cacheHits, promptTokens, completionTokens, peakYuan, offPeakYuan,
            unpricedCalls);
    }

    private static string ModelFromProfile(string? profile)
    {
        var text = (profile ?? string.Empty).Trim();
        var separator = text.IndexOf('|');
        return separator > 0 ? text[..separator] : text;
    }
}
