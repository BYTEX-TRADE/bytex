using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: the stochastic formula applied to Wilder RSI readings, over a separate range lookback.
//   StochRSI = (RSI - lowest RSI in the window) / (highest RSI - lowest RSI) * 100, and 50 when that range is flat.
// Every expected value below is worked out by hand from the closes in the test, not taken from the class.
public class StochasticRsiTests
{
    [Fact]
    public void The_vector_in_the_starter_issue_comes_out_as_the_issue_says()
    {
        // Closes 10, 12, 10, 14, 12, 13 with RSI period 2.
        // RSI: bar 3 is 50, bar 4 is 83.333333, bar 5 is 50, bar 6 is 64.285714.
        // At bar 5 the window (50, 83.333333, 50) has a low of 50, so the reading is 0.
        // At bar 6 the window (83.333333, 50, 64.285714) gives (64.285714 - 50) / 33.333333 * 100 = 300/7.
        StochasticRsi stoch = new(rsiPeriod: 2, rangePeriod: 3);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stoch.UpdateRaw(close);
        }

        stoch.UpdateRaw(12m);
        Check.Close(0m, stoch.Value);
        Assert.True(stoch.IsInitialized);

        stoch.UpdateRaw(13m);
        Check.Close(300m / 7m, stoch.Value);
    }

    [Fact]
    public void Nothing_is_reported_until_the_range_window_holds_enough_rsi_readings()
    {
        StochasticRsi stoch = new(rsiPeriod: 2, rangePeriod: 3);

        Assert.False(stoch.HasInputs);
        Assert.False(stoch.IsInitialized);

        stoch.UpdateRaw(10m);
        Assert.True(stoch.HasInputs);
        Assert.False(stoch.IsInitialized);

        // Two RSI readings fill the RSI, but the three-wide range still needs one more.
        stoch.UpdateRaw(12m);
        stoch.UpdateRaw(10m);
        stoch.UpdateRaw(14m);
        Assert.False(stoch.IsInitialized);

        stoch.UpdateRaw(12m);
        Assert.True(stoch.IsInitialized);
    }

    [Fact]
    public void A_flat_rsi_range_reads_the_middle_of_the_scale()
    {
        // Every close is the same, so the RSI sits at 100 and its range never moves.
        StochasticRsi stoch = new(rsiPeriod: 2, rangePeriod: 2);
        for (int i = 0; i < 4; i++)
        {
            stoch.UpdateRaw(10m);
        }

        Assert.True(stoch.IsInitialized);
        Assert.Equal(50m, stoch.Value);
    }

    [Fact]
    public void Reset_returns_it_to_the_state_of_a_fresh_indicator()
    {
        StochasticRsi stoch = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stoch.UpdateRaw(close);
        }

        Check.Close(0m, stoch.Value);

        stoch.Reset();

        Assert.False(stoch.HasInputs);
        Assert.False(stoch.IsInitialized);
        Assert.Equal(0m, stoch.Value);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(0, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(2, 0));
    }
}
