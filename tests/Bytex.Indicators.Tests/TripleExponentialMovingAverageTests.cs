using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA = 3*EMA1 - 3*EMA2 + EMA3, each stage an EMA of the same period seeded with its
// first input (alpha = 2/(period+1)). Every expectation below is worked out from that
// definition by hand / exact rational arithmetic, not taken from a run of the code.
// Period 3 gives alpha 1/2, so all values are exact dyadic decimals.
public class TripleExponentialMovingAverageTests
{
    // Starter-issue worked case: seven prices of 8 leave every stage at 8; the 16 then
    // moves the stages to 12, 10 and 9, so TEMA = 3*12 - 3*10 + 9 = 15.
    // Two further 16s: stages 14/12/10.5 -> 42 - 36 + 10.5 = 16.5, then
    // stages 15/13.5/12 -> 45 - 40.5 + 12 = 16.5 (the overshoot settles back to price).
    [Fact]
    public void A_step_after_a_flat_series_overshoots_then_settles()
    {
        TripleExponentialMovingAverage tema = new(3);

        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
        }

        Assert.True(tema.IsInitialized);
        Check.Close(8m, tema.Value);

        tema.UpdateRaw(16m);
        Check.Close(15m, tema.Value);

        tema.UpdateRaw(16m);
        Check.Close(16.5m, tema.Value);

        tema.UpdateRaw(16m);
        Check.Close(16.5m, tema.Value);
    }

    // Ramp 10..15 at period 3, stage by stage (alpha 1/2):
    //   price 10: stages 10, 10, 10          -> 30 - 30 + 10        = 10
    //   price 11: stages 10.5, 10.25, 10.125 -> 31.5 - 30.75 + 10.125 = 10.875
    //   price 12: stages 11.25, 10.75, 10.4375 -> 33.75 - 32.25 + 10.4375 = 11.9375
    //   price 13: stages 12.125, 11.4375, 10.9375 -> 36.375 - 34.3125 + 10.9375 = 13
    //   price 14: stages 13.0625, 12.25, 11.59375 -> 39.1875 - 36.75 + 11.59375 = 14.03125
    //   price 15: stages 14.03125, 13.140625, 12.3671875
    //             -> 42.09375 - 39.421875 + 12.3671875 = 15.0390625
    // On a steady ramp TEMA tracks the price itself instead of lagging it like one EMA.
    [Fact]
    public void A_steady_ramp_is_tracked_without_the_single_ema_lag()
    {
        TripleExponentialMovingAverage tema = new(3);
        decimal[] prices = [10m, 11m, 12m, 13m, 14m, 15m];
        decimal[] expected = [10m, 10.875m, 11.9375m, 13m, 14.03125m, 15.0390625m];

        for (int i = 0; i < prices.Length; i++)
        {
            tema.UpdateRaw(prices[i]);
            Check.Close(expected[i], tema.Value);
        }
    }

    [Fact]
    public void Period_one_reproduces_each_input_price()
    {
        TripleExponentialMovingAverage tema = new(1);

        foreach (decimal price in new[] { 5m, 9m, 4m, 4m, 100m })
        {
            tema.UpdateRaw(price);
            Assert.True(tema.IsInitialized);
            Check.Close(price, tema.Value);
        }
    }

    [Fact]
    public void A_constant_series_reads_as_that_constant()
    {
        TripleExponentialMovingAverage tema = new(14);

        for (int i = 0; i < 20; i++)
        {
            tema.UpdateRaw(42m);
            Check.Close(42m, tema.Value);
        }

        Assert.True(tema.IsInitialized);
    }

    [Fact]
    public void It_is_not_initialized_before_the_third_stage_fills()
    {
        TripleExponentialMovingAverage tema = new(3);

        Assert.False(tema.HasInputs);
        tema.UpdateRaw(10m);
        Assert.True(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        tema.UpdateRaw(11m);
        Assert.False(tema.IsInitialized);
        tema.UpdateRaw(12m);
        Assert.True(tema.IsInitialized);
        Assert.Equal(3, tema.Count);
        Assert.Equal("TEMA(3)", tema.Name);
    }

    [Fact]
    public void Reset_clears_every_stage()
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(10m);
        tema.UpdateRaw(20m);
        tema.UpdateRaw(30m);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0, tema.Count);
        Assert.Equal(0m, tema.Value);

        // After reset it behaves like a fresh instance: seeded at the first price.
        tema.UpdateRaw(8m);
        Check.Close(8m, tema.Value);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(-3));
    }
}
