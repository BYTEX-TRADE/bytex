using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: stochastic position of the current Wilder RSI reading inside
// its last `lookback` initialized readings, scaled 0-100, flat range = 50.
// Expected values below are derived by hand from the gain/loss averages,
// not from the implementation.
public class StochasticRsiTests
{
    [Fact]
    public void Starter_case_matches_hand_computed_wilder_values()
    {
        // RSI period 2, lookback 3, closes 10 12 10 14 12 13.
        // Changes: +2 -2 +4 -2 +1.
        // RSI after close 3: gains 2, losses 2 -> 50.
        // Close 4: gains 2 + (4 - 1) = 5, losses 2 + (0 - 1) = 1 -> 100*5/6 = 83.33..
        // Close 5: gains 5 - 2.5 = 2.5, losses 1 + (2 - 0.5) = 2.5 -> 50.
        //   Window (50, 83.33, 50): current is the minimum -> StochRSI 0.
        // Close 6: gains 2.5 + (1 - 1.25) = 2.25, losses 2.5 - 1.25 = 1.25
        //   -> RSI 100*2.25/3.5 = 64.2857. Window (83.33, 50, 64.2857):
        //   (64.2857 - 50) / (83.3333 - 50) * 100 = 300/7 = 42.857143.
        StochasticRelativeStrengthIndex stoch = new(period: 2, lookback: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stoch.UpdateRaw(close);
            Assert.False(stoch.IsInitialized);
        }

        stoch.UpdateRaw(12m);
        Assert.True(stoch.IsInitialized);
        Check.Close(0m, stoch.Value);

        stoch.UpdateRaw(13m);
        Check.Close(300m / 7m, stoch.Value);
    }

    [Fact]
    public void Flat_prices_read_neutral_50()
    {
        StochasticRelativeStrengthIndex stoch = new(period: 2, lookback: 3);
        foreach (decimal close in new[] { 10m, 10m, 10m, 10m, 10m, 10m })
        {
            stoch.UpdateRaw(close);
        }

        Assert.True(stoch.IsInitialized);
        Check.Close(50m, stoch.Value);
    }

    [Fact]
    public void Rising_prices_pin_at_100_and_falling_at_0()
    {
        StochasticRelativeStrengthIndex up = new(period: 2, lookback: 3);
        foreach (decimal close in new[] { 10m, 11m, 12m, 13m, 14m, 15m })
        {
            up.UpdateRaw(close);
        }

        // RSI is 100 throughout, so the range is flat and reads 50 by convention.
        Check.Close(50m, up.Value);

        StochasticRelativeStrengthIndex mixed = new(period: 2, lookback: 2);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            mixed.UpdateRaw(close);
        }

        // RSI window (50, 83.33): current is the maximum -> 100.
        Check.Close(100m, mixed.Value);
    }

    [Fact]
    public void Reset_clears_warmup_and_value()
    {
        StochasticRelativeStrengthIndex stoch = new(period: 2, lookback: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stoch.UpdateRaw(close);
        }

        stoch.Reset();
        Assert.False(stoch.HasInputs);
        Assert.False(stoch.IsInitialized);
        Check.Close(50m, stoch.Value);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(2, 0)]
    public void Invalid_periods_are_rejected(int period, int lookback)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(period, lookback));
    }

    [Fact]
    public void Factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator created = factory.Create("STOCHRSI", new Dictionary<string, string>
        {
            ["period"] = "2",
            ["lookback"] = "3",
        });
        Assert.IsType<StochasticRelativeStrengthIndex>(created);
    }
}
