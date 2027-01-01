using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class TrixTests
{
    [Fact]
    public void Matches_hand_computed_values_for_period_two()
    {
        // ExponentialMovingAverage seeds with the first input and uses alpha = 2 / (period + 1).
        // For period = 2: alpha = 2/3, 1 - alpha = 1/3.
        //
        // Bar 1 (price = 10):
        //   ema1 = 10, ema2 = 10, ema3 = 10
        //   No prior ema3 -> Value = 0, IsInitialized = false
        //
        // Bar 2 (price = 12):
        //   ema1 = (2/3)*12 + (1/3)*10       = 34/3
        //   ema2 = (2/3)*(34/3) + (1/3)*10   = 98/9
        //   ema3 = (2/3)*(98/9) + (1/3)*10   = 286/27
        //   TRIX = (286/27 - 10) / 10 * 100  = 160/27  (5.925925925925925926...)
        //
        // Bar 3 (price = 16):
        //   ema1 = (2/3)*16 + (1/3)*(34/3)     = 130/9
        //   ema2 = (2/3)*(130/9) + (1/3)*(98/9) = 358/27
        //   ema3 = (2/3)*(358/27) + (1/3)*(286/27) = 1002/81 = 334/27
        //   TRIX = (334/27 - 286/27) / (286/27) * 100 = 48/286 * 100 = 2400/143 (16.783216783216783217...)

        Trix trix = new(2);
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(10m);
        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(12m);
        Assert.True(trix.IsInitialized);
        Check.Close(160m / 27m, trix.Value);

        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Check.Close(2400m / 143m, trix.Value);
    }

    [Fact]
    public void Constant_series_produces_zero_trix()
    {
        Trix trix = new(3);
        for (int i = 0; i < 6; i++)
        {
            trix.UpdateRaw(100m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Zero_prior_ema_does_not_divide_by_zero()
    {
        Trix trix = new(1);
        trix.UpdateRaw(0m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(50m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(55m);
        Assert.True(trix.IsInitialized);
        // With period = 1 (alpha = 1), ema3 equals price directly: (55 - 50) / 50 * 100 = 10%.
        Check.Close(10m, trix.Value);
    }

    [Fact]
    public void Reset_clears_state()
    {
        Trix trix = new(2);
        trix.UpdateRaw(10m);
        trix.UpdateRaw(12m);
        Assert.True(trix.IsInitialized);

        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Refuses_invalid_periods()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(-10));
    }
}
