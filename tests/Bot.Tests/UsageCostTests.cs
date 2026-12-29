using System.Globalization;
using Bot.Core.Runtime;

namespace Bot.Tests;

public sealed class UsageCostTests
{
    [Theory]
    [InlineData("2026-12-29T10:00:00+08:00", true)]
    [InlineData("2026-12-29T11:59:00+08:00", true)]
    [InlineData("2026-12-29T12:00:00+08:00", false)]
    [InlineData("2026-12-29T13:59:00+08:00", false)]
    [InlineData("2026-12-29T14:00:00+08:00", true)]
    [InlineData("2026-12-29T17:59:00+08:00", true)]
    [InlineData("2026-12-29T18:00:00+08:00", false)]
    [InlineData("2026-12-26T10:00:00+08:00", false)]
    [InlineData("2026-12-27T15:00:00+08:00", false)]
    [InlineData("2026-12-29T02:00:00Z", true)]
    public void Peak_hours_are_based_on_beijing_weekday(string time, bool expected)
    {
        var timestamp = DateTimeOffset.Parse(time, CultureInfo.InvariantCulture).ToUnixTimeSeconds();
        Assert.Equal(expected, UsageCostEstimator.IsPeak(timestamp));
    }

    [Fact]
    public void Cost_estimate_splits_peak_offpeak_and_today_all()
    {
        var todayStart = DateTimeOffset.Parse("2026-12-29T00:00:00+08:00", CultureInfo.InvariantCulture).ToUnixTimeSeconds();
        var rows = new[]
        {
            new UsageCostRow(
                DateTimeOffset.Parse("2026-12-29T10:00:00+08:00", CultureInfo.InvariantCulture).ToUnixTimeSeconds(),
                "deepseek-flash", 1_000_000, 1_000_000, 1_000_000),
            new UsageCostRow(
                DateTimeOffset.Parse("2026-12-29T20:00:00+08:00", CultureInfo.InvariantCulture).ToUnixTimeSeconds(),
                "deepseek-v4-pro", 2_000_000, 1_000_000, 1_000_000),
            new UsageCostRow(
                DateTimeOffset.Parse("2026-12-28T10:00:00+08:00", CultureInfo.InvariantCulture).ToUnixTimeSeconds(),
                "deepseek-chat", 0, 1_000_000, 0),
        };

        var estimate = UsageCostEstimator.Estimate(rows, todayStart);

        Assert.Equal(10.04m, estimate.Today.PeakYuan);
        Assert.Equal(18.30m, estimate.Today.OffPeakYuan);
        Assert.Equal(28.34m, estimate.Today.TotalYuan);
        Assert.Equal(12.04m, estimate.All.PeakYuan);
        Assert.Equal(18.30m, estimate.All.OffPeakYuan);
        Assert.Equal(30.34m, estimate.All.TotalYuan);
        Assert.Equal(0, estimate.All.UnpricedRequests);
    }

    [Fact]
    public void Model_aliases_map_to_flash_and_unknown_models_are_unpriced()
    {
        var flash = new ModelRate(0.02m, 1.00m, 4.00m);
        var pro = new ModelRate(0.15m, 4.50m, 13.50m);

        Assert.Equal(flash, UsageCostEstimator.RateFor("deepseek-chat"));
        Assert.Equal(flash, UsageCostEstimator.RateFor("deepseek-reasoner"));
        Assert.Equal(flash, UsageCostEstimator.RateFor("deepseek-v4.1-flash"));
        Assert.Equal(pro, UsageCostEstimator.RateFor("deepseek-v4-pro"));
        Assert.Null(UsageCostEstimator.RateFor("unknown-model"));

        var estimate = UsageCostEstimator.Estimate(
            new[] { new UsageCostRow(0, "unknown-model", 100, 200, 300) }, 0);
        Assert.Equal(1, estimate.All.UnpricedRequests);
        Assert.Equal(0m, estimate.All.TotalYuan);
    }
}
