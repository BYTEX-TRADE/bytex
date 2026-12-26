using Bytex.Core.Model.Identifiers;
using Xunit;

namespace ReboundSpeed.Tests;

public class ReboundDetectorTests
{
    // Window of 8 bars, a fall of at least 10 percent over at least 2 bars.
    private static ReboundDetector Detector() => new(lookbackBars: 8, minDrop: 0.10m, minFallBars: 2);

    private static List<Rebound?> Feed(ReboundDetector detector, params (decimal High, decimal Low, decimal Close)[] bars) =>
        bars.Select(b => detector.Update(b.High, b.Low, b.Close)).ToList();

    private static readonly (decimal, decimal, decimal) Flat = (90m, 89m, 90m);

    [Fact]
    public void A_rebound_as_long_as_the_fall_is_fast()
    {
        // Peak 100 on bar 5, trough 80 on bar 7: a fall of 2 bars, midpoint 90.
        List<Rebound?> seen = Feed(Detector(), Flat, Flat, Flat, Flat, Flat,
            (100m, 95m, 96m), (95m, 85m, 86m), (86m, 80m, 82m), (88m, 82m, 87m), (91m, 87m, 90m));

        Assert.All(seen.Take(9), Assert.Null);
        Assert.Equal(new Rebound(100m, 80m, FallBars: 2, RiseBars: 2), seen[9]);
        Assert.True(seen[9]!.IsFast);
    }

    [Fact]
    public void One_bar_more_than_the_fall_is_slow()
    {
        List<Rebound?> seen = Feed(Detector(), Flat, Flat, Flat, Flat, Flat,
            (100m, 95m, 96m), (95m, 85m, 86m), (86m, 80m, 82m), (88m, 82m, 87m), (89m, 86m, 88m), (91m, 87m, 90m));

        Assert.Equal(new Rebound(100m, 80m, 2, 3), seen[10]);
        Assert.False(seen[10]!.IsFast);
    }

    [Fact]
    public void A_close_just_under_the_midpoint_does_not_count_even_when_the_high_is_above_it()
    {
        List<Rebound?> seen = Feed(Detector(), Flat, Flat, Flat, Flat, Flat,
            (100m, 95m, 96m), (95m, 85m, 86m), (86m, 80m, 82m), (99m, 82m, 89.99m));

        Assert.All(seen, Assert.Null);
    }

    [Theory]
    [InlineData(90.01, false)] // a fall of 9.99 percent
    [InlineData(90.00, true)]  // exactly 10 percent
    public void The_fall_has_to_reach_the_minimum_depth(decimal trough, bool expected)
    {
        List<Rebound?> seen = Feed(Detector(), (91m, 91m, 91m), (91m, 91m, 91m), (91m, 91m, 91m), (91m, 91m, 91m), (91m, 91m, 91m),
            (100m, 95m, 96m), (95m, 93m, 94m), (94m, trough, 92m), (98m, 92m, 97m));

        Assert.Equal(expected, seen[8] is not null);
    }

    [Fact]
    public void A_fall_shorter_than_the_minimum_is_ignored()
    {
        List<Rebound?> seen = Feed(Detector(), Flat, Flat, Flat, Flat, Flat, Flat,
            (100m, 95m, 96m), (86m, 80m, 82m), (91m, 87m, 90m));

        Assert.All(seen, Assert.Null);
    }

    [Fact]
    public void Each_trough_is_reported_once_and_a_lower_one_can_be_reported_again()
    {
        List<Rebound?> seen = Feed(Detector(), Flat, Flat, Flat, Flat, Flat,
            (100m, 95m, 96m), (95m, 85m, 86m), (86m, 80m, 82m), (91m, 87m, 90m), (92m, 90m, 91m), (85m, 78m, 79m), (93m, 85m, 92m));

        Assert.NotNull(seen[8]);
        Assert.Null(seen[9]);
        Assert.Null(seen[10]);
        Assert.Equal(new Rebound(100m, 78m, 5, 1), seen[11]);
    }

    [Fact]
    public void The_latest_of_equal_highs_and_lows_is_used()
    {
        List<Rebound?> seen = Feed(Detector(), Flat, Flat, Flat, Flat,
            (100m, 95m, 96m), (100m, 95m, 96m), (95m, 80m, 86m), (86m, 80m, 82m), (91m, 87m, 90m));

        Assert.Equal(new Rebound(100m, 80m, 2, 1), seen[8]);
    }

    [Fact]
    public void Nothing_is_reported_before_the_window_is_full()
    {
        List<Rebound?> seen = Feed(Detector(), (100m, 95m, 96m), (95m, 85m, 86m), (86m, 80m, 82m), (91m, 87m, 90m));

        Assert.All(seen, Assert.Null);
    }

    [Fact]
    public void A_peak_that_leaves_the_window_no_longer_counts()
    {
        // The high of 100 is 8 bars old on the last bar, so the window only holds prices between 80 and 91.
        List<Rebound?> seen = Feed(Detector(), (100m, 95m, 96m), (81m, 80m, 81m), (81m, 80m, 81m), (81m, 80m, 81m), (81m, 80m, 81m),
            (81m, 80m, 81m), (81m, 80m, 81m), (81m, 80m, 81m), (91m, 81m, 91m));

        Assert.All(seen, Assert.Null);
    }

    [Fact]
    public void Reset_replays_identically()
    {
        ReboundDetector detector = Detector();
        (decimal, decimal, decimal)[] bars = [Flat, Flat, Flat, Flat, Flat, (100m, 95m, 96m), (95m, 85m, 86m), (86m, 80m, 82m), (91m, 87m, 90m)];
        List<Rebound?> first = Feed(detector, bars);
        detector.Reset();
        Assert.False(detector.IsReady);
        Assert.Equal(first, Feed(detector, bars));
    }

    [Theory]
    [InlineData(1, 0.05, 3)]
    [InlineData(168, 0, 3)]
    [InlineData(168, 1, 3)]
    [InlineData(168, 0.05, 0)]
    public void Settings_that_mean_nothing_are_refused(int lookback, decimal drop, int fall) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReboundDetector(lookback, drop, fall));
}

public class SizeTests
{
    private static ReboundSpeedConfig Config(decimal cost = 0m, decimal share = 0.95m) => new()
    {
        MarketKey = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT"),
        CandleSeries = Bytex.Core.Model.Data.CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider"),
        RiskFraction = 0.01m,
        CostPerSide = cost,
        MaxBalanceShare = share,
    };

    [Fact]
    public void A_stop_out_costs_the_risk_budget() =>
        Assert.Equal(20m, ReboundSpeedStrategy.Size(100_000m, 1_000m, 950m, Config())); // 1,000 of risk over 50 a unit

    [Fact]
    public void Costs_on_both_sides_are_part_of_the_loss()
    {
        // 50 of distance plus 1 percent of 1,000 and of 950 is 69.5 a unit.
        decimal size = ReboundSpeedStrategy.Size(100_000m, 1_000m, 950m, Config(cost: 0.01m));
        Assert.Equal(1_000m, Math.Round(size * 69.5m, 10));
    }

    [Fact]
    public void A_near_stop_is_capped_by_the_balance_share() =>
        Assert.Equal(95m, ReboundSpeedStrategy.Size(100_000m, 1_000m, 999m, Config()));

    [Theory]
    [InlineData(0, 1000, 950)]
    [InlineData(100000, 950, 950)]
    [InlineData(100000, 900, 950)]
    [InlineData(100000, 1000, 0)]
    public void Without_a_balance_or_a_stop_under_the_entry_there_is_no_order(decimal balance, decimal entry, decimal stop) =>
        Assert.Equal(0m, ReboundSpeedStrategy.Size(balance, entry, stop, Config()));
}
