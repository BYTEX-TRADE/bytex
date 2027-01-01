using Bytex.Core.Model;

namespace Bytex.Indicators.Tests;

public class StochasticRsiTests
{
    [Fact]
    public void Matches_independently_derived_wilder_rsi_and_stochastic_values()
    {
        // RSI period 2, stochastic range lookback 3, closes: 10, 12, 10, 14, 12, 13
        // Wilder RSI readings once initialized:
        //   close 3 (10): avgGain=1, avgLoss=1 => RSI = 50
        //   close 4 (14): avgGain=2.5, avgLoss=0.5 => RSI = 500/6
        //   close 5 (12): avgGain=1.25, avgLoss=1.25 => RSI = 50  => window [50, 500/6, 50] => StochRSI = 0
        //   close 6 (13): avgGain=1.125, avgLoss=0.625 => RSI = 450/7 => window [500/6, 50, 450/7] => StochRSI = 300/7
        StochasticRsi stochRsi = new(rsiPeriod: 2, stochasticPeriod: 3);

        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value, 12);

        stochRsi.UpdateRaw(closes[5]);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(300m / 7m, stochRsi.Value, 12);
    }

    [Fact]
    public void Reports_fifty_when_rsi_range_is_flat()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 2, stochasticPeriod: 3);

        foreach (decimal price in new[] { 10m, 11m, 12m, 13m, 14m })
        {
            stochRsi.UpdateRaw(price);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void Reset_clears_state_and_reproduces_identical_output()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 2, stochasticPeriod: 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        foreach (decimal c in closes)
        {
            stochRsi.UpdateRaw(c);
        }
        decimal first = stochRsi.Value;

        stochRsi.Reset();
        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        foreach (decimal c in closes)
        {
            stochRsi.UpdateRaw(c);
        }
        Assert.Equal(first, stochRsi.Value);
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(-1, 14)]
    [InlineData(14, 0)]
    [InlineData(14, -3)]
    public void Rejects_non_positive_periods(int rsiPeriod, int stochPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, stochPeriod));
    }

    [Fact]
    public void Factory_creates_stochrsi_with_custom_parameters_and_price_type()
    {
        BuiltinIndicatorFactory factory = new();
        StochasticRsi indicator = Assert.IsType<StochasticRsi>(
            factory.Create("STOCHRSI", new Dictionary<string, string>
            {
                ["rsi"] = "5",
                ["stoch"] = "3",
                ["priceType"] = "Mid",
            }));

        Assert.Equal("STOCHRSI(5,3)", indicator.Name);
        Assert.Equal(5, indicator.RsiPeriod);
        Assert.Equal(3, indicator.StochasticPeriod);
        Assert.Equal(PriceType.Mid, indicator.PriceType);
    }
}
