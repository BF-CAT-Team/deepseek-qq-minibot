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
        AppendSection(builder, "今日", today, cost.Today, search.Today, vision.Today);
        AppendSection(builder, "累计", all, cost.All, search.All, vision.All);
        builder.AppendLine();

        builder.Append("联网搜索：今日 ").Append(Format(search.Today.ExecutedSearches))
            .Append(" 次 · 累计 ").Append(Format(search.All.ExecutedSearches)).AppendLine(" 次");
        builder.Append("  额外消耗：今日 ").Append(Format(search.Today.TotalTokens))
            .Append(" Token / 模型费 ¥").Append(Yuan(search.Today.ModelYuan))
            .Append(" · 累计 ").Append(Format(search.All.TotalTokens))
            .Append(" Token / 模型费 ¥").Append(Yuan(search.All.ModelYuan)).AppendLine();
        builder.Append("  搜索费：今日 ¥").Append(Yuan(search.Today.SearchApiFeeYuan))
            .Append(" · 累计 ¥").Append(Yuan(search.All.SearchApiFeeYuan)).AppendLine();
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
        if (cost.All.UnpricedRequests > 0 || vision.All.UnpricedCalls > 0 || search.All.UnpricedStages > 0)
        {
            builder.Append("  另有未识别模型：请求 ").Append(Format(cost.All.UnpricedRequests))
                .Append(" 次 / 识图 ").Append(Format(vision.All.UnpricedCalls))
                .Append(" 次 / 搜索阶段 ").Append(Format(search.All.UnpricedStages)).AppendLine(" 个，未计入估算");
        }

        return builder.ToString().TrimEnd();
    }

    private static void AppendSection(StringBuilder builder, string label, UsageTotals stats,
        CostBreakdown cost, SearchUsageTotals search, VisionUsageTotals vision)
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
        AppendCostLine(builder, "  费用估算 ¥", CostParts(cost, search, vision));
    }

    private static void AppendCostLine(StringBuilder builder, string prefix,
        (decimal Peak, decimal OffPeak, decimal SearchFee) parts)
    {
        var total = parts.Peak + parts.OffPeak + parts.SearchFee;
        builder.Append(prefix).Append(Yuan(total))
            .Append("（模型高峰 ¥").Append(Yuan(parts.Peak))
            .Append(" / 模型低谷 ¥").Append(Yuan(parts.OffPeak))
            .Append(" / 搜索费 ¥").Append(Yuan(parts.SearchFee)).AppendLine("）");
    }

    private static (decimal Peak, decimal OffPeak, decimal SearchFee) CostParts(
        CostBreakdown cost, SearchUsageTotals search, VisionUsageTotals vision) =>
        (cost.PeakYuan + vision.PeakYuan, cost.OffPeakYuan + vision.OffPeakYuan, search.SearchApiFeeYuan);

    private static string Format(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Yuan(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
