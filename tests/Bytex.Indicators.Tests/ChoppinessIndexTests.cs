using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void Period_must_allow_a_logarithm_base_greater_than_one(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Two_adjacent_steps_give_zero_and_two_identical_ranges_give_one_hundred()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(2m, 1m, 2m);
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        chop.Update(3m, 2m, 3m);
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value); // (1 + 1) / 2

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        chop.Update(2m, 0m, 1m);
        chop.Update(2m, 0m, 1m);
        Assert.Equal(100m, chop.Value); // (2 + 2) / 2, with no carry from the pre-reset close
    }

    [Fact]
    public void Gaps_survive_eviction_of_the_previous_close_and_a_flat_window_recovers()
    {
        // Hand-derived TRs: 2, 2, 5, 2, 5, 0.5, 0, 0, 3, 2, 5, 4.
        // Expected values computed independently with Python decimal at precision 50:
        // 100 * (Decimal(path) / Decimal(span)).ln() / Decimal(3).ln()
        (decimal High, decimal Low, decimal Close, decimal Expected)[] rows =
        [
            (10, 8, 9, 0),
            (11, 9, 10, 0),
            (15, 13, 14, 22.875625083857774m),  // 9 / 7
            (14, 12, 13, 36.907024642854256m),  // 9 / 6
            (9, 8, 8.5m, 49.061575798149261m),  // 12 / 7
            (9, 9, 9, 20.311401357501229m),     // 7.5 / 6
            (9, 9, 9, 155.172858507268064m),    // 5.5 / 1, no clipping
            (9, 9, 9, 0),                       // zero span despite a nonzero path
            (12, 10, 11, 0),
            (13, 11, 12, 20.311401357501229m),
            (11, 7, 9, 46.497352071792717m),
            (12, 8, 9, 55.172858507268064m),
        ];

        ChoppinessIndex chop = new(3);
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            chop.Update(Make.Bar(row.High, row.Low, row.Close));
            Assert.Equal(i >= 2, chop.IsInitialized);
            Check.Close(row.Expected, chop.Value, 0.000000000001m, $"bar {i + 1}");
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(14)]
    public void Every_full_window_matches_a_fresh_scan_of_the_original_bars(int period)
    {
        ChoppinessIndex chop = new(period);
        Ohlcv[] bars = Series.Bars;
        for (int i = 0; i < bars.Length; i++)
        {
            chop.Update(bars[i].High, bars[i].Low, bars[i].Close);
            int first = i + 1 - period;
            if (first < 0)
            {
                Assert.False(chop.IsInitialized);
                Assert.Equal(0m, chop.Value);
                continue;
            }

            decimal path = 0m;
            for (int j = first; j <= i; j++)
            {
                Ohlcv b = bars[j];
                decimal previous = j == 0 ? b.Close : bars[j - 1].Close;
                path += Math.Max(b.High - b.Low, Math.Max(Math.Abs(b.High - previous), Math.Abs(b.Low - previous)));
            }

            Ohlcv[] window = bars[first..(i + 1)];
            decimal span = window.Max(b => b.High) - window.Min(b => b.Low);
            decimal expected = (decimal)(100 * Math.Log((double)(path / span)) / Math.Log(period));
            Check.Close(expected, chop.Value, 0.000000000001m, $"bar {i + 1}");
        }
    }

    [Fact]
    public void Raw_prices_are_zero_width_bars_and_reset_forgets_the_last_close()
    {
        ChoppinessIndex chop = new(2);
        foreach (decimal price in new[] { 5m, 7m, 6m })
        {
            chop.UpdateRaw(price);
        }

        Check.Close(158.496250072115618m, chop.Value, 0.000000000001m);
        chop.Reset();
        Assert.Equal(0m, chop.Value);
        chop.UpdateRaw(100m);
        chop.UpdateRaw(101m);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void An_inverted_bar_does_not_change_the_window_or_the_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(2m, 1m, 2m);
        Assert.Throws<ArgumentOutOfRangeException>(() => chop.Update(9m, 10m, 9m));
        Assert.False(chop.IsInitialized);
        chop.Update(3m, 2m, 3m);
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_one_tick_span_is_preserved_at_a_large_price_offset()
    {
        ChoppinessIndex chop = new(2);
        decimal high = decimal.MaxValue;
        chop.Update(high, high - 1m, high);
        chop.Update(high, high - 1m, high);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Tiny_ranges_remain_after_a_full_decimal_span_rolls_out()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(decimal.MaxValue, decimal.MinValue, 0m);
        chop.Update(1e-28m, 0m, 0m);
        chop.Update(1e-28m, 0m, 0m);
        Assert.Equal(100m, chop.Value);
    }
}
