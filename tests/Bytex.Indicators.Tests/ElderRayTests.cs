using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Elder Ray: bull power = high - EMA(close), bear power = low - EMA(close), conventionally EMA(13).
// The EMA is seeded with the first close and smoothed with alpha = 2 / (period + 1), the engine's EMA rule,
// so the powers are the textbook ones once the average has seen a full period.
public class ElderRayTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period 3, alpha = 2 / (3 + 1) = 0.5
        // bar   H   L   C    EMA                       bull = H - EMA   bear = L - EMA
        // 1     11  9   10   10 (seed)                 1                -1
        // 2     13  11  12   0.5*12 + 0.5*10   = 11    2                 0
        // 3     15  13  14   0.5*14 + 0.5*11   = 12.5  2.5               0.5
        // 4     14  12  13   0.5*13 + 0.5*12.5 = 12.75 1.25             -0.75
        ElderRay elderRay = new(3);

        elderRay.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Check.Close(10m, elderRay.Ema);
        Check.Close(1m, elderRay.BullPower);
        Check.Close(-1m, elderRay.BearPower);
        Assert.False(elderRay.IsInitialized);

        elderRay.Update(Make.Bar(high: 13m, low: 11m, close: 12m));
        Check.Close(11m, elderRay.Ema);
        Check.Close(2m, elderRay.BullPower);
        Check.Close(0m, elderRay.BearPower);
        Assert.False(elderRay.IsInitialized);

        elderRay.Update(Make.Bar(high: 15m, low: 13m, close: 14m));
        Check.Close(12.5m, elderRay.Ema);
        Check.Close(2.5m, elderRay.BullPower);
        Check.Close(0.5m, elderRay.BearPower);
        Assert.True(elderRay.IsInitialized);

        elderRay.Update(Make.Bar(high: 14m, low: 12m, close: 13m));
        Check.Close(12.75m, elderRay.Ema);
        Check.Close(1.25m, elderRay.BullPower);
        Check.Close(-0.75m, elderRay.BearPower);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(13)]
    public void Every_bar_matches_a_naive_reference(int period)
    {
        // The reference is the definition written out plainly, not the engine's EMA class:
        // seed with the first close, then ema = alpha * close + (1 - alpha) * ema.
        decimal alpha = 2m / (period + 1);
        decimal ema = 0m;
        ElderRay elderRay = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            Ohlcv bar = Series.Bars[i];
            ema = i == 0 ? bar.Close : alpha * bar.Close + (1m - alpha) * ema;

            elderRay.Update(Make.Bar(bar));

            Check.Close(ema, elderRay.Ema, because: $"EMA, index {i}");
            Check.Close(bar.High - ema, elderRay.BullPower, because: $"bull power, index {i}");
            Check.Close(bar.Low - ema, elderRay.BearPower, because: $"bear power, index {i}");
            Assert.Equal(i + 1 >= period, elderRay.IsInitialized);
        }
    }

    [Fact]
    public void The_default_period_is_thirteen_and_it_waits_for_it()
    {
        ElderRay elderRay = new();
        Assert.Equal(13, elderRay.Period);
        Assert.Equal("ELDERRAY(13)", elderRay.Name);

        for (int i = 1; i <= 12; i++)
        {
            elderRay.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
            Assert.True(elderRay.HasInputs);
            Assert.False(elderRay.IsInitialized, $"after {i} bars");
        }

        elderRay.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
        Assert.True(elderRay.IsInitialized);
    }

    [Fact]
    public void A_flat_market_has_no_power_on_either_side()
    {
        ElderRay elderRay = new(3);
        for (int i = 0; i < 5; i++)
        {
            elderRay.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.Equal(100m, elderRay.Ema);
        Assert.Equal(0m, elderRay.BullPower);
        Assert.Equal(0m, elderRay.BearPower);
    }

    [Fact]
    public void Bull_minus_bear_is_the_bar_range()
    {
        // Both powers are measured against the same average, so the average cancels:
        // bull - bear = (high - ema) - (low - ema) = high - low, whatever the EMA has settled to.
        ElderRay elderRay = new(4);
        foreach (Ohlcv bar in Series.Bars)
        {
            elderRay.Update(Make.Bar(bar));
            Check.Close(bar.High - bar.Low, elderRay.BullPower - elderRay.BearPower);
        }
    }

    [Fact]
    public void It_refuses_what_it_cannot_measure()
    {
        // A single price has no high and no low, so bull and bear power would be the same number
        // measured twice. Refusing says so instead of reporting it.
        ElderRay elderRay = new();

        Assert.Throws<NotSupportedException>(() => elderRay.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => elderRay.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => elderRay.Update(Make.Trade(100m)));
        Assert.False(elderRay.HasInputs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-13)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ElderRay(period));
    }

    [Fact]
    public void Reset_forgets_the_average()
    {
        ElderRay elderRay = new(3);
        elderRay.Update(Make.Bar(high: 1000m, low: 900m, close: 950m));
        elderRay.Update(Make.Bar(high: 1000m, low: 900m, close: 950m));

        elderRay.Reset();

        Assert.False(elderRay.HasInputs);
        Assert.False(elderRay.IsInitialized);
        Assert.Equal(0m, elderRay.Ema);
        Assert.Equal(0m, elderRay.BullPower);
        Assert.Equal(0m, elderRay.BearPower);

        // Seeded afresh from this close; the old 950 average would leave the EMA near 475.
        elderRay.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.Equal(10m, elderRay.Ema);
        Assert.Equal(1m, elderRay.BullPower);
        Assert.Equal(-1m, elderRay.BearPower);
    }
}
