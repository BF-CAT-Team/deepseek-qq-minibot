namespace Bot.Core.Runtime;

/// <summary>用于费用估算的一条请求记录（Token 均为 API 实际返回的 usage）。</summary>
public sealed record UsageCostRow(
    long SentAt,
    string Model,
    long CacheHitTokens,
    long CacheMissTokens,
    long CompletionTokens);

/// <summary>人民币元为单位的谷价；高峰价 = 谷价 × 2。</summary>
public sealed record ModelRate(decimal CacheHit, decimal CacheMiss, decimal Output);

/// <summary>一段时间的高峰/低谷估算费用（人民币元）。</summary>
public sealed record CostBreakdown(decimal PeakYuan, decimal OffPeakYuan, int UnpricedRequests)
{
    public decimal TotalYuan => PeakYuan + OffPeakYuan;
}

public sealed record CostEstimate(CostBreakdown Today, CostBreakdown All);

/// <summary>
/// 按 DeepSeek 官方价格页估算费用（2026-12-29 核对）。
/// <para>
/// 谷价为基准，高峰为谷价的 2 倍。高峰时段：北京时间周一至周五 9:00–12:00、14:00–18:00，
/// 周末全天为谷价；只按星期判断，不单独处理法定节假日。历史调用也统一按当前牌价估算，不是官方账单。
/// </para>
/// </summary>
public static class UsageCostEstimator
{
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);

    /// <summary>deepseek-flash 及旧名 deepseek-chat / deepseek-reasoner 等按 Flash 计。</summary>
    private static readonly ModelRate Flash = new(0.02m, 1.00m, 4.00m);

    private static readonly ModelRate Pro = new(0.15m, 4.50m, 13.50m);

    public static CostEstimate Estimate(IReadOnlyList<UsageCostRow> rows, long todayStartUnix)
    {
        decimal todayPeak = 0, todayOffPeak = 0, allPeak = 0, allOffPeak = 0;
        int todayUnpriced = 0, allUnpriced = 0;

        foreach (var row in rows)
        {
            var rate = RateFor(row.Model);
            if (rate is null)
            {
                allUnpriced++;
                if (row.SentAt >= todayStartUnix)
                {
                    todayUnpriced++;
                }

                continue;
            }

            var peak = IsPeak(row.SentAt);
            var cost = TokenCost(rate, row.CacheHitTokens, row.CacheMissTokens, row.CompletionTokens, peak);
            if (peak)
            {
                allPeak += cost;
            }
            else
            {
                allOffPeak += cost;
            }

            if (row.SentAt >= todayStartUnix)
            {
                if (peak)
                {
                    todayPeak += cost;
                }
                else
                {
                    todayOffPeak += cost;
                }
            }
        }

        return new CostEstimate(
            new CostBreakdown(todayPeak, todayOffPeak, todayUnpriced),
            new CostBreakdown(allPeak, allOffPeak, allUnpriced));
    }

    /// <summary>一组 Token 按指定模型单价计费；peak=true 时按高峰价（谷价 × 2）。</summary>
    public static decimal TokenCost(ModelRate rate, long cacheHitTokens, long cacheMissTokens,
        long completionTokens, bool peak)
    {
        var cost = (cacheHitTokens * rate.CacheHit
                    + cacheMissTokens * rate.CacheMiss
                    + completionTokens * rate.Output) / 1_000_000m;
        return peak ? cost * 2m : cost;
    }

    public static ModelRate? RateFor(string? model)
    {
        var name = (model ?? string.Empty).Trim().ToLowerInvariant();
        if (name.StartsWith("deepseek-v4-pro", StringComparison.Ordinal))
        {
            return Pro;
        }

        if (name.StartsWith("deepseek-flash", StringComparison.Ordinal)
            || name.StartsWith("deepseek-v4-flash", StringComparison.Ordinal)
            || name.StartsWith("deepseek-v4.1-flash", StringComparison.Ordinal)
            || name is "deepseek-chat" or "deepseek-reasoner")
        {
            return Flash;
        }

        return null;
    }

    public static bool IsPeak(long sentAtUnix)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(sentAtUnix).ToOffset(ChinaOffset);
        if (time.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        var minutes = time.Hour * 60 + time.Minute;
        return (minutes >= 9 * 60 && minutes < 12 * 60)
               || (minutes >= 14 * 60 && minutes < 18 * 60);
    }
}
