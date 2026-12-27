using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    [Fact]
    public void The_two_period_examples_give_the_exact_endpoints()
    {
        // The issue's worked examples: (1 + 1) / (3 - 1) = 1 and (2 + 2) / (2 - 0) = 2.
        ChoppinessIndex trend = new(2);
        trend.Update(Make.Bar(2m, 1m, 2m));
        trend.Update(Make.Bar(3m, 2m, 3m));
        Assert.True(trend.IsInitialized);
        Assert.Equal(0m, trend.Value);

        ChoppinessIndex sideways = new(2);
        sideways.Update(Make.Bar(2m, 0m, 1m));
        sideways.Update(Make.Bar(2m, 0m, 1m));
        Assert.True(sideways.IsInitialized);
        Assert.Equal(100m, sideways.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Every_bar_matches_the_independent_decimal_reference(int period)
    {
        // Support/choppiness.py rebuilds each window with Python Decimal.log10 at 80 digits.
        // The table keeps 24 decimal places. Allow 1e-22 CHOP points for decimal rounding.
        ChoppinessIndex chop = new(period);
        Assert.Equal(period, chop.Period);
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        for (int i = 0; i < ChoppinessSeries.Bars.Length; i++)
        {
            var row = ChoppinessSeries.Bars[i];
            decimal? expected = period switch
            {
                2 => row.Chop2,
                5 => row.Chop5,
                14 => row.Chop14,
                _ => throw new ArgumentOutOfRangeException(nameof(period)),
            };

            chop.Update(Make.Bar(row.High, row.Low, row.Close));

            Assert.True(chop.HasInputs);
            Assert.Equal(expected.HasValue, chop.IsInitialized);
            if (expected is { } value)
            {
                Check.Close(value, chop.Value, 1e-22m, because: $"period {period}, index {i}");
            }
            else
            {
                Assert.Equal(0m, chop.Value);
            }
        }
    }

    [Fact]
    public void A_flat_window_reports_zero_even_if_it_starts_with_a_gap()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(2m, 0m, 1m);
        chop.Update(2m, 0m, 1m);
        Assert.Equal(100m, chop.Value);

        chop.UpdateRaw(10m);
        chop.UpdateRaw(10m); // TRs 9 and 0, but both bars have the same price.
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.UpdateRaw(10m); // Now both true ranges have fallen to zero.
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(11m, 9m, 10m);
        chop.Update(11m, 9m, 10m);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void The_first_full_window_can_be_entirely_flat()
    {
        ChoppinessIndex chop = new();
        for (int i = 1; i <= 2 * ChoppinessIndex.DefaultPeriod; i++)
        {
            chop.Update(Make.Bar(50m, 50m, 50m));
            Assert.True(chop.HasInputs);
            Assert.Equal(i >= 14, chop.IsInitialized);
            Assert.Equal(0m, chop.Value);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_gap_counts_until_its_bar_leaves_even_after_the_previous_close_has_left(int direction)
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(10m + 3m * direction);
        Assert.Equal(0m, chop.Value); // (0 + 3) / 3 = 1

        chop.UpdateRaw(10m + 2m * direction);
        Assert.Equal(200m, chop.Value); // (3 + 1) / 1 = 4

        chop.UpdateRaw(10m + 3m * direction);
        Assert.Equal(100m, chop.Value); // (1 + 1) / 1 = 2
    }

    [Fact]
    public void The_factory_feeds_quote_midpoints_and_trades_as_single_prices()
    {
        BuiltinIndicatorFactory factory = new();
        ChoppinessIndex chop = Assert.IsType<ChoppinessIndex>(
            factory.Create("chop", new Dictionary<string, string> { ["period"] = "2" }));
        Assert.Equal(2, chop.Period);

        chop.Update(Make.Quote(bid: 9m, ask: 11m));
        chop.Update(Make.Trade(13m));
        chop.UpdateRaw(12m);
        Assert.Equal(200m, chop.Value); // The midpoint was 10, so (3 + 1) / 1 = 4.
    }

    [Fact]
    public void Reset_forgets_the_last_close_and_both_extremes_on_replay()
    {
        ChoppinessIndex chop = new(5);
        decimal[] first = Replay();
        chop.UpdateRaw(1000m);
        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
        Assert.Equal(first, Replay());

        decimal[] Replay()
        {
            decimal[] values = new decimal[ChoppinessSeries.Bars.Length];
            for (int i = 0; i < values.Length; i++)
            {
                var row = ChoppinessSeries.Bars[i];
                chop.Update(row.High, row.Low, row.Close);
                Assert.Equal(i >= 4, chop.IsInitialized);
                values[i] = chop.Value;
            }

            return values;
        }
    }

    [Fact]
    public void Evicting_a_large_range_preserves_small_ranges_without_drift()
    {
        // Each full pair after eviction gives 100 * log2(0.3 / 0.2), from Python Decimal.
        ChoppinessIndex chop = new(2);
        chop.Update(1e28m, 0m, 0m);
        for (int i = 0; i < 5000; i++)
        {
            chop.Update(0.1m, 0m, 0.1m);
            chop.Update(0.2m, 0m, 0.1m);
            Check.Close(58.496250072115618145373894m, chop.Value, 1e-22m);
        }
    }

    [Fact]
    public void A_sum_too_large_for_decimal_still_has_a_representable_index()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(6e28m, 0m, 0m);
        chop.Update(6e28m, 0m, 0m);
        Assert.Equal(100m, chop.Value);

        chop.Update(3e28m, 0m, 0m); // 9e28 / 6e28 = 1.5
        Check.Close(58.496250072115618145373894m, chop.Value, 1e-22m);
        chop.Update(0.1m, 0m, 0m);
        chop.Update(0.2m, 0m, 0m);
        Check.Close(58.496250072115618145373894m, chop.Value, 1e-22m);
    }

    [Fact]
    public void The_price_span_and_a_single_true_range_can_cross_the_decimal_limits()
    {
        ChoppinessIndex trend = new(3);
        trend.UpdateRaw(-5e28m);
        trend.UpdateRaw(0m);
        trend.UpdateRaw(5e28m);
        Assert.True(trend.IsInitialized);
        Assert.Equal(0m, trend.Value); // Both the sum and the span are 1e29.

        ChoppinessIndex chop = new(2);
        chop.Update(decimal.MaxValue, decimal.MinValue, 0m);
        chop.Update(decimal.MaxValue, 0m, 0m);
        // The first true range is twice the second, giving a ratio of 3/2.
        Check.Close(58.496250072115618145373894m, chop.Value, 1e-22m);
    }

    [Fact]
    public void A_straight_move_with_mixed_decimal_scales_cannot_give_a_negative_index()
    {
        // Rounding each range first would make the sum one unit short of the span.
        ChoppinessIndex chop = new(2);
        chop.Update(0.7m, 0.4m, 0.7m);
        chop.Update(1e28m, 0.7m, 1e28m);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_small_overlap_is_visible_even_when_a_double_ratio_would_round_to_one()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(1m, 0m, 0m);
        chop.Update(1e-20m, 0m, 0m);
        // 100 * log2(1 + 1e-20), from Python Decimal.
        Check.Close(1.4426950409e-18m, chop.Value, 1e-25m);

        chop.Reset();
        chop.Update(1m, 0m, 0m);
        chop.Update(1e-28m, 0m, 0m);
        Check.Close(1.44e-26m, chop.Value, 1e-28m);
    }

    [Fact]
    public void Roundoff_at_the_upper_endpoint_reads_exactly_one_hundred()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(1m + 1e-26m);
        chop.UpdateRaw(0m);
        chop.UpdateRaw(1m); // Ratio 2 + 1e-26, within 1e-24 CHOP points of 100.
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_to_a_tiny_price_range_does_not_overflow_the_ratio()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(1e28m);
        chop.UpdateRaw(0m);
        chop.UpdateRaw(1e-28m);
        // 100 * log2(1e56 + 1), from Python Decimal.
        Check.Close(18602.797331369229148073788805m, chop.Value, 1e-22m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>("period", () => new ChoppinessIndex(period));
    }
}
