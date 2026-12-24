using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Adam White's Vertical Horizontal Filter over a rolling window of N price changes (N + 1 values):
// VHF = (max(P) - min(P)) / sum(|P_i - P_{i-1}|), bounded in [0, 1], reporting 0 on a flat window.
public class VerticalHorizontalFilterTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3 (window of 4 prices, 3 consecutive changes)
        // Prices:  10, 12, 11, 14, 13, 13, 13
        // Bar 4: [10, 12, 11, 14] -> range = 4, sum = |2| + |1| + |3| = 6 -> 4/6 = 2/3
        // Bar 5: [12, 11, 14, 13] -> range = 3, sum = |1| + |3| + |1| = 5 -> 3/5 = 0.6
        // Bar 6: [11, 14, 13, 13] -> range = 3, sum = |3| + |1| + |0| = 4 -> 3/4 = 0.75
        // Bar 7: [14, 13, 13, 13] -> range = 1, sum = |1| + |0| + |0| = 1 -> 1/1 = 1
        VerticalHorizontalFilter vhf = new(3);

        vhf.UpdateRaw(10m);
        vhf.UpdateRaw(12m);
        vhf.UpdateRaw(11m);
        Assert.True(vhf.HasInputs);
        Assert.False(vhf.IsInitialized);
        Assert.Equal(0m, vhf.Value);

        vhf.UpdateRaw(14m);
        Assert.True(vhf.IsInitialized);
        Check.Close(2m / 3m, vhf.Value);

        vhf.UpdateRaw(13m);
        Assert.Equal(0.6m, vhf.Value);

        vhf.UpdateRaw(13m);
        Assert.Equal(0.75m, vhf.Value);

        vhf.UpdateRaw(13m);
        Assert.Equal(1m, vhf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(28)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        VerticalHorizontalFilter vhf = new(period);
        List<decimal> closes = [];

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            closes.Add(Series.Bars[i].Close);
            vhf.Update(Make.Bar(Series.Bars[i]));

            if (closes.Count <= period)
            {
                Assert.False(vhf.IsInitialized, $"bar {i}");
                continue;
            }

            Assert.True(vhf.IsInitialized, $"bar {i}");
            decimal expected = ReferenceVhf(closes, closes.Count - period - 1, period);
            Check.Close(expected, vhf.Value, because: $"period {period}, index {i}");
            Assert.InRange(vhf.Value, 0m, 1m);
        }
    }

    [Fact]
    public void Monotone_trends_equal_one_in_either_direction()
    {
        VerticalHorizontalFilter up = new(5);
        VerticalHorizontalFilter down = new(5);

        for (int i = 0; i <= 10; i++)
        {
            up.UpdateRaw(100m + i * 2.5m);
            down.UpdateRaw(200m - i * 1.75m);
        }

        Assert.True(up.IsInitialized);
        Assert.True(down.IsInitialized);
        Assert.Equal(1m, up.Value);
        Assert.Equal(1m, down.Value);
    }

    [Fact]
    public void A_flat_window_reports_zero_instead_of_dividing_by_zero()
    {
        VerticalHorizontalFilter vhf = new(4);
        for (int i = 0; i < 6; i++)
        {
            vhf.UpdateRaw(100m);
        }

        Assert.True(vhf.IsInitialized);
        Assert.Equal(0m, vhf.Value);
    }

    [Fact]
    public void Alternating_chop_converges_to_one_over_period()
    {
        const int period = 8;
        VerticalHorizontalFilter vhf = new(period);

        for (int i = 0; i <= period + 4; i++)
        {
            vhf.UpdateRaw(i % 2 == 0 ? 100m : 110m);
        }

        Assert.True(vhf.IsInitialized);
        Assert.Equal(1m / period, vhf.Value);
    }

    [Fact]
    public void Eviction_preserves_precision_after_a_large_price_jump_and_handles_large_constant_prices()
    {
        // Evicting a 1e28 step from the rolling change sum must not erase the following small 0.1 and 0.2 steps.
        VerticalHorizontalFilter vhf = new(2);
        vhf.UpdateRaw(1e28m);
        vhf.UpdateRaw(0m);
        vhf.UpdateRaw(0.1m);
        vhf.UpdateRaw(0.3m);

        Assert.True(vhf.IsInitialized);
        Assert.Equal(1m, vhf.Value);

        VerticalHorizontalFilter largeFlat = new(3);
        for (int i = 0; i < 5; i++)
        {
            largeFlat.UpdateRaw(5e28m);
        }

        Assert.True(largeFlat.IsInitialized);
        Assert.Equal(0m, largeFlat.Value);
    }

    [Fact]
    public void Quote_updates_respect_the_configured_price_type()
    {
        VerticalHorizontalFilter bid = new(2, PriceType.Bid);
        VerticalHorizontalFilter ask = new(2, PriceType.Ask);

        // Bid rises monotonically (100 -> 101 -> 102 => VHF = 1); ask alternates (105 -> 107 -> 105 => VHF = 0.5).
        bid.Update(Make.Quote(bid: 100m, ask: 105m));
        bid.Update(Make.Quote(bid: 101m, ask: 107m));
        bid.Update(Make.Quote(bid: 102m, ask: 105m));

        ask.Update(Make.Quote(bid: 100m, ask: 105m));
        ask.Update(Make.Quote(bid: 101m, ask: 107m));
        ask.Update(Make.Quote(bid: 102m, ask: 105m));

        Assert.Equal(1m, bid.Value);
        Assert.Equal(0.5m, ask.Value);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        VerticalHorizontalFilter vhf = new(4);
        decimal[] inputs = [50m, 53m, 51m, 56m, 54m, 59m];

        foreach (decimal x in inputs)
        {
            vhf.UpdateRaw(x);
        }

        decimal expected = vhf.Value;
        vhf.Reset();

        Assert.False(vhf.HasInputs);
        Assert.False(vhf.IsInitialized);
        Assert.Equal(0m, vhf.Value);

        foreach (decimal x in inputs)
        {
            vhf.UpdateRaw(x);
        }

        Assert.True(vhf.IsInitialized);
        Assert.Equal(expected, vhf.Value);
    }

    private static decimal ReferenceVhf(IReadOnlyList<decimal> prices, int startIndex, int period)
    {
        decimal high = prices[startIndex];
        decimal low = prices[startIndex];
        decimal sum = 0m;

        for (int i = startIndex + 1; i <= startIndex + period; i++)
        {
            decimal current = prices[i];
            if (current > high) { high = current; }
            if (current < low) { low = current; }
            sum += Math.Abs(current - prices[i - 1]);
        }

        return sum == 0m ? 0m : (high - low) / sum;
    }
}
