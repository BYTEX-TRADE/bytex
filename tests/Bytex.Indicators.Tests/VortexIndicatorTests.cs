using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class VortexIndicatorTests
{
    [Fact]
    public void Extreme_movements_keep_both_ratios_and_expire_exactly()
    {
        VortexIndicator vortex = new(2);
        vortex.UpdateRaw(decimal.MinValue);
        vortex.UpdateRaw(decimal.MaxValue);
        vortex.UpdateRaw(decimal.MinValue);
        Assert.Equal((1m, 1m), (vortex.Positive, vortex.Negative));

        vortex.UpdateRaw(1m);
        vortex.Update(3m, 1m, 2m);
        vortex.Update(4m, 2m, 3m);
        Assert.Equal((1.25m, 0.25m), (vortex.Positive, vortex.Negative));
    }

    [Fact]
    public void Two_transitions_require_three_bars_and_share_the_same_true_range_sum()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(10m, 8m, 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(12m, 9m, 11m));
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));

        vortex.Update(Make.Bar(13m, 10m, 12m));

        // VM+ = 4 + 4, VM- = 1 + 2, TR = 3 + 3.
        Assert.True(vortex.IsInitialized);
        Assert.Equal(8m / 6m, vortex.Positive);
        Assert.Equal(3m / 6m, vortex.Negative);
    }

    [Fact]
    public void A_period_of_one_needs_the_previous_bar_and_keeps_only_one_transition()
    {
        VortexIndicator vortex = new(1);
        vortex.Update(12m, 7m, 10m);
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));

        vortex.Update(17m, 11m, 15m); // From 7 to 17 and 12 to 11, over a true range of 17 - 10.
        Assert.True(vortex.IsInitialized);
        Assert.Equal((10m / 7m, 1m / 7m), (vortex.Positive, vortex.Negative));

        vortex.Update(14m, 9m, 13m);
        Assert.Equal((3m / 6m, 8m / 6m), (vortex.Positive, vortex.Negative));
    }

    [Fact]
    public void Unequal_gaps_roll_out_of_both_numerators_and_the_denominator_together()
    {
        VortexIndicator vortex = new(3);
        vortex.Update(12m, 8m, 10m);
        // Each triple below is (VM+, VM-, TR). Neither gap is the width of its bar.
        vortex.Update(20m, 17m, 18m); // (12, 5, 10) up from 10, high - low is 3.
        vortex.Update(15m, 11m, 13m); // (2, 9, 7) down from 18, high - low is 4.
        Assert.False(vortex.IsInitialized);
        vortex.Update(16m, 12m, 15m); // (5, 3, 4)
        Assert.True(vortex.IsInitialized);
        Assert.Equal((19m / 21m, 17m / 21m), (vortex.Positive, vortex.Negative));

        vortex.Update(18m, 14m, 17m); // (6, 2, 4) replaces the gap up.
        Assert.Equal((13m / 15m, 14m / 15m), (vortex.Positive, vortex.Negative));

        vortex.Update(17m, 12m, 13m); // (3, 6, 5) replaces the gap down.
        Assert.Equal((14m / 13m, 11m / 13m), (vortex.Positive, vortex.Negative));
    }

    [Fact]
    public void Zero_true_range_returns_zero_even_when_the_window_still_contains_movement()
    {
        VortexIndicator vortex = new(2);
        vortex.UpdateRaw(10m);
        vortex.UpdateRaw(10m);
        vortex.UpdateRaw(10m);
        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));

        vortex.Update(16m, 12m, 15m); // (6, 2, 6)
        Assert.Equal((1m, 2m / 6m), (vortex.Positive, vortex.Negative));
        vortex.UpdateRaw(15m);       // (3, 1, 0) from the previous low and high to its close.
        Assert.Equal((9m / 6m, 3m / 6m), (vortex.Positive, vortex.Negative));
        vortex.UpdateRaw(15m);       // The window now sums to (3, 1, 0).
        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));

        vortex.Update(14m, 9m, 10m);
        Assert.Equal((1m / 6m, 1m), (vortex.Positive, vortex.Negative));
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_replays_every_decimal_bit_for_bit()
    {
        VortexIndicator vortex = new(2);
        var bars = new[]
        {
            Make.Bar(12m, 7m, 10m), Make.Bar(17m, 11m, 15m),
            Make.Bar(14m, 9m, 13m), Make.Bar(8m, 5m, 7m),
        };

        int[] Replay()
        {
            List<int> bits = [];
            for (int i = 0; i < bars.Length; i++)
            {
                vortex.Update(bars[i]);
                Assert.True(vortex.HasInputs);
                Assert.Equal(i >= 2, vortex.IsInitialized);
                bits.AddRange(decimal.GetBits(vortex.Positive));
                bits.AddRange(decimal.GetBits(vortex.Negative));
            }

            return [.. bits];
        }

        int[] original = Replay();
        Assert.Equal((4m / 14m, 17m / 14m), (vortex.Positive, vortex.Negative));
        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));
        Assert.Equal(original, Replay());
    }

    [Fact]
    public void A_raw_value_a_quote_midpoint_and_a_trade_each_supply_all_three_prices()
    {
        VortexIndicator raw = new(1);
        VortexIndicator quote = new(1);
        VortexIndicator trade = new(1);
        VortexIndicator bar = new(1);
        VortexIndicator[] all = [raw, quote, trade, bar];
        foreach (var vortex in all)
        {
            vortex.Update(13m, 7m, 11m);
        }

        raw.UpdateRaw(15m);
        quote.Update(Make.Quote(13m, 17m, bidSize: 1m, askSize: 9m));
        trade.Update(Make.Trade(15m, size: 100m));
        bar.Update(Make.Bar(15m, 15m, 15m));

        // A bar on either side of the single price makes the choice of price observable in both transitions.
        foreach (var vortex in all)
        {
            Assert.True(vortex.IsInitialized);
            Assert.Equal((8m / 4m, 2m / 4m), (vortex.Positive, vortex.Negative));
            vortex.Update(14m, 10m, 12m);
            Assert.Equal((1m / 5m, 5m / 5m), (vortex.Positive, vortex.Negative));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(14)]
    public void Both_lines_match_a_fresh_sum_over_each_window(int period)
    {
        VortexIndicator vortex = new(period);
        (decimal?[] positive, decimal?[] negative) = Reference.Vortex(Series.Bars, period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));

            Assert.Equal(i >= period, vortex.IsInitialized);
            Assert.Equal(positive[i] ?? 0m, vortex.Positive);
            Assert.Equal(negative[i] ?? 0m, vortex.Negative);
        }
    }

    [Fact]
    public void Gaps_count_from_the_previous_close_and_expire_with_their_movements()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(10m, 8m, 9m);
        vortex.Update(15m, 14m, 15m); // Gap up. VM+ = 7, VM- = 4, TR = 15 - 9.
        vortex.Update(12m, 9m, 11m);  // Gap down. VM+ = 2, VM- = 6, TR = 15 - 9.
        Assert.Equal((9m / 12m, 10m / 12m), (vortex.Positive, vortex.Negative));

        vortex.Update(13m, 10m, 12m); // Replaces the gap up with VM+ = 4, VM- = 2, TR = 3.
        Assert.Equal((6m / 9m, 8m / 9m), (vortex.Positive, vortex.Negative));
    }

    [Fact]
    public void A_flat_window_initializes_and_clears_both_lines_when_movement_rolls_out()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 3; i++)
        {
            vortex.Update(Make.Bar(5m, 5m, 5m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));

        vortex.UpdateRaw(7m);
        Assert.Equal((1m, 1m), (vortex.Positive, vortex.Negative));

        vortex.UpdateRaw(7m);
        vortex.UpdateRaw(7m);
        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>("period", () => new VortexIndicator(period));
    }

    [Theory]
    [InlineData("VORTEX", null, 14)]
    [InlineData("vortex", "1", 1)]
    [InlineData("VoRtEx", "3", 3)]
    public void The_factory_period_counts_transitions_for_every_spelling(string name, string? period, int expected)
    {
        BuiltinIndicatorFactory factory = new();
        Dictionary<string, string> parameters = new();
        if (period is not null)
        {
            parameters["period"] = period;
        }

        Assert.Contains("VORTEX", factory.Names);
        var vortex = Assert.IsType<VortexIndicator>(factory.Create(name, parameters));
        Assert.Equal(expected, vortex.Period);
        for (int i = 0; i < expected; i++)
        {
            vortex.UpdateRaw(10m);
            Assert.False(vortex.IsInitialized);
        }

        vortex.Update(13m, 11m, 12m);
        Assert.True(vortex.IsInitialized);
        Assert.Equal((1m, 1m / 3m), (vortex.Positive, vortex.Negative));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void The_factory_rejects_nonpositive_periods(string period)
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Throws<ArgumentOutOfRangeException>("period", () =>
            factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = period }));
    }

    [Fact]
    public void The_factory_rejects_a_fractional_period()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Throws<ArgumentException>("period", () =>
            factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "1.5" }));
    }
}
