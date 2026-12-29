using System.Globalization;
using System.Text;

namespace Bot.Core.Runtime;

/// <summary>把用量统计排成 `#统计` 的回复正文。</summary>
public static class UsageReport
{
    public static string Build(DateTimeOffset localNow, UsageTotals today, UsageTotals all,
        CostEstimate cost, SearchUsageEstimate search, VisionUsageEstimate vision)
    {
        var builder = new StringBuilder();
        builder.Append("📊 机器人用量（本地日志，截至 ")
            .Append(localNow.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture))
            .AppendLine("）");
        AppendSection(builder, "今日", today);
        AppendSection(builder, "累计", all);

        builder.Append("联网搜索：今日 ").Append(Format(search.Today.ExecutedSearches))
            .Append(" 次 · 累计 ").Append(Format(search.All.ExecutedSearches)).AppendLine(" 次");
        builder.Append("  额外消耗：今日 ").Append(Format(search.Today.TotalTokens))
            .Append(" Token / ¥").Append(Yuan(search.Today.TotalYuan))
            .Append(" · 累计 ").Append(Format(search.All.TotalTokens))
            .Append(" Token / ¥").Append(Yuan(search.All.TotalYuan)).AppendLine("（含搜索费）");
        if (search.All.MissingUsageSearches > 0)
        {
            var withUsage = Math.Max(0, search.All.ExecutedSearches - search.All.MissingUsageSearches);
            builder.Append("  累计 Token 仅含 ").Append(Format(withUsage)).Append('/')
                .Append(Format(search.All.ExecutedSearches)).AppendLine(" 次有分段用量的搜索");
        }

        builder.Append("DS识图：今日 ").Append(Format(vision.Today.Calls))
            .Append(" 次 · 累计 ").Append(Format(vision.All.Calls)).AppendLine(" 次");
        builder.Append("  缓存命中：今日 ").Append(Format(vision.Today.CacheHits))
            .Append(" 次 · 累计 ").Append(Format(vision.All.CacheHits))
            .Append(" 次 · 已缓存 ").Append(Format(vision.CachedEntries)).AppendLine(" 条");
        builder.Append("  识图消耗：今日 ").Append(Format(vision.Today.TotalTokens))
            .Append(" Token / ¥").Append(Yuan(vision.Today.TotalYuan))
            .Append(" · 累计 ").Append(Format(vision.All.TotalTokens))
            .Append(" Token / ¥").Append(Yuan(vision.All.TotalYuan)).AppendLine();

        AppendCost(builder, cost, search, vision);
        return builder.ToString().TrimEnd();
    }

    private static void AppendCost(StringBuilder builder, CostEstimate cost,
        SearchUsageEstimate search, VisionUsageEstimate vision)
    {
        var todayPeak = cost.Today.PeakYuan + vision.Today.PeakYuan;
        var todayOffPeak = cost.Today.OffPeakYuan + vision.Today.OffPeakYuan;
        var allPeak = cost.All.PeakYuan + vision.All.PeakYuan;
        var allOffPeak = cost.All.OffPeakYuan + vision.All.OffPeakYuan;
        var todaySearchFee = search.Today.SearchApiFeeYuan;
        var allSearchFee = search.All.SearchApiFeeYuan;

        builder.Append("费用估算（含识图与搜索费，按官方当前牌价，仅供参考；deepseek-chat 按 Flash 计）：").AppendLine();
        builder.Append("  今日 ¥").Append(Yuan(todayPeak + todayOffPeak + todaySearchFee))
            .Append("（模型高峰 ¥").Append(Yuan(todayPeak))
            .Append(" / 模型低谷 ¥").Append(Yuan(todayOffPeak))
            .Append(" / 搜索费 ¥").Append(Yuan(todaySearchFee)).AppendLine("）");
        builder.Append("  累计 ¥").Append(Yuan(allPeak + allOffPeak + allSearchFee))
            .Append("（模型高峰 ¥").Append(Yuan(allPeak))
            .Append(" / 模型低谷 ¥").Append(Yuan(allOffPeak))
            .Append(" / 搜索费 ¥").Append(Yuan(allSearchFee)).AppendLine("）");
        if (cost.All.UnpricedRequests > 0 || vision.All.UnpricedCalls > 0 || search.All.UnpricedStages > 0)
        {
            builder.Append("  另有未识别模型：请求 ").Append(Format(cost.All.UnpricedRequests))
                .Append(" 次 / 识图 ").Append(Format(vision.All.UnpricedCalls))
                .Append(" 次 / 搜索阶段 ").Append(Format(search.All.UnpricedStages)).AppendLine(" 个，未计入估算");
        }
    }

    private static void AppendSection(StringBuilder builder, string label, UsageTotals stats)
    {
        builder.Append(label)
            .Append("：调用 ").Append(Format(stats.Requests))
            .Append(" 次（对话 ").Append(Format(stats.ChatRequests))
            .Append(" / 总结 ").Append(Format(stats.SummaryRequests))
            .Append(" / 失败 ").Append(Format(stats.FailedRequests))
            .Append('）');
        if (stats.LatencySamples > 0)
        {
            builder.Append(" · 平均延迟 ")
                .Append((stats.AverageLatencyMs / 1000d).ToString("0.0", CultureInfo.InvariantCulture))
                .Append(" 秒");
        }

        builder.AppendLine();
        builder.Append("  Token ").Append(Format(stats.TotalTokens))
            .Append(" = 输入 ").Append(Format(stats.PromptTokens))
            .Append(" + 输出 ").Append(Format(stats.CompletionTokens)).AppendLine();
        builder.Append("  缓存命中 ").Append(Format(stats.CacheHitTokens))
            .Append("（").Append((stats.CacheHitRatio * 100).ToString("0.0", CultureInfo.InvariantCulture))
            .Append("%），未命中 ").Append(Format(stats.CacheMissTokens)).AppendLine();
    }

    private static string Format(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Yuan(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
