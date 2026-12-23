using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX (Hutson, 1983): 1-bar percentage rate of change of a triple-smoothed EMA.
// All three EMAs use the engine's first-value seed convention; IsInitialized turns true once
// both a previous EMA3 exists and the third EMA has warmed up (max(2, period) inputs) with a non-zero prior EMA3.
public class TrixTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3 => alpha = 2 / (3 + 1) = 0.5
        // i   x     EMA1    EMA2     EMA3       TRIX (%)
        // 0   100   100     100      100        (not initialized: first bar)
        // 1   108   104     102      101        (not initialized: Count=2 < 3)
        // 2   116   110     106      103.5      (103.5 - 101) / 101 * 100 = 250 / 101
        // 3   104   107     106.5    105        (105 - 103.5) / 103.5 * 100 = 150 / 103.5
        // 4    92    99.5   103      104        (104 - 105) / 105 * 100 = -100 / 105
        Trix trix = new(3);
        decimal[] inputs = [100m, 108m, 116m, 104m, 92m];

        trix.UpdateRaw(inputs[0]);
        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(inputs[1]);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(inputs[2]);
        Assert.True(trix.IsInitialized);
        Check.Close(250m / 101m, trix.Value, because: "bar 2");

        trix.UpdateRaw(inputs[3]);
        Assert.True(trix.IsInitialized);
        Check.Close(150m / 103.5m, trix.Value, because: "bar 3");

        trix.UpdateRaw(inputs[4]);
        Assert.True(trix.IsInitialized);
        Check.Close(-100m / 105m, trix.Value, because: "bar 4");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(15)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Trix(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            if (want[i] is { } expected)
            {
                Assert.True(trix.IsInitialized, $"index {i} should be initialized");
                Check.Close(expected, trix.Value, because: $"index {i}");
            }
            else
            {
                Assert.False(trix.IsInitialized, $"index {i} should not be initialized");
                Assert.Equal(0m, trix.Value);
            }
        }
    }

    [Fact]
    public void Period_one_reduces_to_one_bar_percentage_rate_of_change()
    {
        // When N = 1, alpha = 1 so EMA1 = EMA2 = EMA3 = x, and TRIX(1) == ROC(1).
        Trix trix = new(1);
        RateOfChange roc = new(1);

        foreach (decimal price in new[] { 100m, 110m, 99m, 123.75m })
        {
            trix.UpdateRaw(price);
            roc.UpdateRaw(price);
            Assert.Equal(roc.IsInitialized, trix.IsInitialized);
            Check.Close(roc.Value, trix.Value);
        }
    }

    [Fact]
    public void A_constant_series_gives_zero()
    {
        Trix trix = new(5);
        for (int i = 0; i < 15; i++)
        {
            trix.UpdateRaw(42.5m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_zero_prior_triple_ema_does_not_throw_or_initialize()
    {
        Trix trix = new(2);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // Bar 2: previous EMA3 is still 0, current EMA3 becomes positive -> still undefined on this bar.
        trix.UpdateRaw(12m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // Bar 3: previous EMA3 is now positive -> TRIX is well-defined and initialized.
        trix.UpdateRaw(12m);
        Assert.True(trix.IsInitialized);
        Assert.True(trix.Value > 0m);
    }

    [Fact]
    public void Uptrend_is_positive_and_downtrend_is_negative()
    {
        Trix up = new(4);
        Trix down = new(4);
        for (int i = 1; i <= 20; i++)
        {
            up.UpdateRaw(100m + i * 2m);
            down.UpdateRaw(200m - i * 2m);
        }

        Assert.True(up.IsInitialized && up.Value > 0m);
        Assert.True(down.IsInitialized && down.Value < 0m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-15)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void Bars_and_trades_feed_the_indicator()
    {
        Trix fromBars = new(3);
        Trix fromTrades = new(3);
        foreach (decimal price in new[] { 100m, 108m, 116m, 104m })
        {
            fromBars.Update(Make.Bar(price, price, price, price));
            fromTrades.Update(Make.Trade(price: price));
        }

        Assert.True(fromBars.IsInitialized);
        Assert.Equal(fromBars.Value, fromTrades.Value);
    }

    [Fact]
    public void Reset_clears_all_three_inner_averages_and_prior_value()
    {
        Trix trix = new(3);
        foreach (decimal p in new[] { 500m, 600m, 700m, 800m })
        {
            trix.UpdateRaw(p);
        }

        Assert.True(trix.IsInitialized);

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(100m);
        trix.UpdateRaw(108m);
        trix.UpdateRaw(116m);
        Assert.True(trix.IsInitialized);
        Check.Close(250m / 101m, trix.Value);
    }
}
