using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_require_three_bars_and_can_exceed_one()
    {
        VortexIndicator vi = new(2);
        vi.Update(Make.Bar(10m, 8m, 9m));
        Assert.True(vi.HasInputs);
        vi.Update(Make.Bar(12m, 9m, 11m));
        Assert.False(vi.IsInitialized);
        Assert.Equal((0m, 0m), (vi.Plus, vi.Minus));

        vi.Update(Make.Bar(13m, 10m, 12m));
        Assert.True(vi.IsInitialized);
        // Ranges 3 + 3. High-to-low distances 4 + 4, low-to-high 1 + 2.
        Assert.Equal((8m / 6m, 3m / 6m), (vi.Plus, vi.Minus));
    }

    [Fact]
    public void Gaps_use_the_previous_close_and_drop_at_the_left_boundary()
    {
        VortexIndicator vi = new(1);
        vi.Update(10m, 8m, 9m);
        vi.Update(16m, 14m, 15m); // Gap up, range 16 - 9.
        Assert.Equal((8m / 7m, 4m / 7m), (vi.Plus, vi.Minus));
        vi.Update(12m, 9m, 10m); // Gap down, range 15 - 9.
        Assert.Equal((2m / 6m, 7m / 6m), (vi.Plus, vi.Minus));
    }

    [Fact]
    public void A_zero_range_clears_both_lines_without_losing_readiness()
    {
        VortexIndicator vi = new(2);
        vi.Update(12m, 6m, 9m);
        vi.UpdateRaw(10m);
        vi.UpdateRaw(10m);
        Assert.Equal((4m, 2m), (vi.Plus, vi.Minus));
        vi.UpdateRaw(10m);
        Assert.True(vi.IsInitialized);
        Assert.Equal((0m, 0m), (vi.Plus, vi.Minus));
        vi.UpdateRaw(8m);
        Assert.Equal((1m, 1m), (vi.Plus, vi.Minus));
    }

    [Fact]
    public void Zero_range_with_nonzero_movement_clears_both_lines_at_startup_and_after_a_move()
    {
        VortexIndicator vi = new(2);
        vi.Update(Make.Bar(10m, 6m, 9m));
        vi.Update(Make.Bar(9m, 9m, 9m));
        vi.Update(Make.Bar(9m, 9m, 9m));
        // The movements sum to 3 and 1 even though both ranges are zero.
        Assert.True(vi.IsInitialized);
        Assert.Equal((0m, 0m), (vi.Plus, vi.Minus));

        vi.Update(Make.Bar(12m, 8m, 10m));
        Assert.Equal((3m / 4m, 1m / 4m), (vi.Plus, vi.Minus));
        vi.Update(Make.Bar(10m, 10m, 10m));
        vi.Update(Make.Bar(10m, 10m, 10m));
        Assert.True(vi.IsInitialized);
        Assert.Equal((0m, 0m), (vi.Plus, vi.Minus));
    }

    [Fact]
    public void Every_window_of_the_shared_series_matches_a_fresh_calculation() => CheckEveryWindow(Series.Bars);

    [Fact]
    public void Every_four_bar_path_on_three_price_levels_matches_a_fresh_calculation()
    {
        var levels = Enumerable.Range(0, 3);
        Ohlcv[] bars = (from low in levels
                        from high in levels
                        from close in levels
                        where low <= close && close <= high
                        select new Ohlcv(close, high, low, close, 1m)).ToArray();
        Assert.Equal(10, bars.Length);

        // 10⁴ paths, each with 3 + 2 + 1 complete windows for periods 1, 2 and 3.
        var paths = from a in bars
                    from b in bars
                    from c in bars
                    from d in bars
                    select new[] { a, b, c, d };
        foreach (Ohlcv[] path in paths)
        {
            CheckEveryWindow(path);
        }
    }

    private static void CheckEveryWindow(Ohlcv[] bars)
    {
        for (int n = 1; n < bars.Length; n++)
        {
            VortexIndicator vi = new(n);
            for (int i = 0; i < bars.Length; i++)
            {
                vi.Update(Make.Bar(bars[i]));
                Assert.Equal(i >= n, vi.IsInitialized);
                if (i < n) { continue; }

                // Work from the original bars in integer ticks. Rebuild each
                // window independently using the three-candidate true range.
                long plus = 0, minus = 0, range = 0;
                for (int j = i - n + 1; j <= i; j++)
                {
                    long high = Ticks(bars[j].High);
                    long low = Ticks(bars[j].Low);
                    long close = Ticks(bars[j - 1].Close);
                    plus += Math.Abs(high - Ticks(bars[j - 1].Low));
                    minus += Math.Abs(low - Ticks(bars[j - 1].High));
                    range += Math.Max(high - low, Math.Max(Math.Abs(high - close), Math.Abs(low - close)));
                }

                var expected = range == 0 ? (0m, 0m) : (plus / (decimal)range, minus / (decimal)range);
                if (expected != (vi.Plus, vi.Minus))
                {
                    Assert.Fail($"Period {n}, bar {i}: expected {expected}, got {(vi.Plus, vi.Minus)} from {string.Join(", ", bars.Skip(i - n).Take(n + 1))}");
                }
            }
        }

        static long Ticks(decimal value) => decimal.ToInt64(value * 10000m);
    }

    [Fact]
    public void Reflecting_and_rescaling_the_price_axis_exchanges_the_two_lines()
    {
        VortexIndicator normal = new(5);
        VortexIndicator reflected = new(5);
        foreach (Ohlcv bar in Series.Bars)
        {
            normal.Update(bar.High, bar.Low, bar.Close);
            reflected.Update(Shift(bar.Low), Shift(bar.High), Shift(bar.Close));
            Assert.Equal((normal.Plus, normal.Minus), (reflected.Minus, reflected.Plus));
        }

        static decimal Shift(decimal value) => 500m - 3.75m * value;
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(5, 1)]
    [InlineData(11, 1)]
    [InlineData(12, 2)]
    public void A_mixed_scale_span_rounds_only_after_division(int ticks, int roundedTicks)
    {
        const decimal unit = 1e-28m;
        VortexIndicator vi = new(1);
        vi.Update(10m, ticks * unit, 5m);
        vi.Update(10m, 2m, 5m);
        // (10 - ticks × 10⁻²⁸) / 8. Rounding the numerator first loses
        // the fifth tick. Four and twelve test both midpoint directions.
        Assert.Equal((1.25m - roundedTicks * unit, 1m), (vi.Plus, vi.Minus));
    }

    [Fact]
    public void A_wide_span_does_not_erase_the_smallest_tick_on_eviction()
    {
        VortexIndicator vi = new(2);
        const decimal unit = 1e-28m;
        vi.Update(decimal.MaxValue, decimal.MinValue, 0m);
        vi.Update(decimal.MaxValue, decimal.MinValue, decimal.MaxValue);
        vi.Update(2m * unit, 0m, unit);
        // Both sums round to three times MaxValue over three times MaxValue.
        Assert.Equal((1m, 1m), (vi.Plus, vi.Minus));
        vi.Update(3m * unit, unit, 2m * unit);
        vi.Update(4m * unit, 2m * unit, 3m * unit);
        // The two extreme bars have left. Only 6 and 2 ticks over 4 remain.
        Assert.Equal((1.5m, 0.5m), (vi.Plus, vi.Minus));
    }

    [Fact]
    public void A_gap_too_large_for_the_result_does_not_advance_an_exact_window()
    {
        VortexIndicator vi = new(2);
        vi.Update(decimal.MaxValue, decimal.MinValue, 0m);
        vi.Update(decimal.MaxValue, decimal.MinValue, 0m);
        vi.UpdateRaw(1e-28m);
        Assert.Equal((1.5m, 1.5m), (vi.Plus, vi.Minus));
        // Evicting the initial range leaves a MaxValue-sized move over two ticks.
        Assert.Throws<OverflowException>(() => vi.UpdateRaw(2e-28m));
        Assert.Equal((1.5m, 1.5m), (vi.Plus, vi.Minus));
        vi.UpdateRaw(decimal.MaxValue);
        Assert.Equal((2m, 2m), (vi.Plus, vi.Minus));
    }

    [Fact]
    public void An_unrepresentable_second_ratio_leaves_the_previous_transition_intact()
    {
        VortexIndicator vi = new(1);
        vi.UpdateRaw(decimal.MaxValue);
        vi.Update(decimal.MaxValue, 0m, 0m);
        Assert.Equal((0m, 1m), (vi.Plus, vi.Minus));
        // The next Plus would be 1. It must stay 0 if Minus overflows.
        Assert.Throws<OverflowException>(() => vi.UpdateRaw(0.01m));
        Assert.Equal((0m, 1m), (vi.Plus, vi.Minus));
        vi.UpdateRaw(1m);
        Assert.Equal((1m, decimal.MaxValue - 1m), (vi.Plus, vi.Minus));
    }

    [Fact]
    public void Reset_before_the_first_full_window_discards_the_seed_and_all_partial_sums()
    {
        VortexIndicator vi = new(2);
        vi.Update(99m, 0m, 20m);
        vi.UpdateRaw(42m);
        vi.Reset();
        Assert.False(vi.HasInputs);
        Assert.False(vi.IsInitialized);
        vi.Update(Make.Trade(5m));
        vi.Update(Make.Quote(4m, 6m));
        Assert.False(vi.IsInitialized);
        vi.UpdateRaw(5m);
        Assert.True(vi.IsInitialized);
        Assert.Equal((0m, 0m), (vi.Plus, vi.Minus));
    }
}
