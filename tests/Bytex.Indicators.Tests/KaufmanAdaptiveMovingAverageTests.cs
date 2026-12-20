namespace Bytex.Indicators.Tests;

// Kaufman adaptive moving average. Expected values computed independently with a
// Decimal reference implementation of the definition (ER, SC, seed = SMA(period)).
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Values_match_independent_reference()
    {
        decimal[] series = [100m, 101m, 102m, 101m, 103m, 104m, 103m, 105m, 106m, 105m, 107m, 108m, 110m, 109m, 111m];
        KaufmanAdaptiveMovingAverage kama = new(10);

        for (int i = 0; i < 9; i++)
        {
            kama.UpdateRaw(series[i]);
            Assert.False(kama.IsInitialized);
        }

        kama.UpdateRaw(series[9]);
        Assert.True(kama.IsInitialized);
        Assert.Equal(103m, kama.Value); // SMA of first 10

        kama.UpdateRaw(series[10]);
        Assert.Equal(103.6045094654716042693309963m, kama.Value);
        kama.UpdateRaw(series[11]);
        Assert.Equal(104.2687883738499184274166408m, kama.Value);
        kama.UpdateRaw(series[12]);
        Assert.Equal(105.2256469226024583500447331m, kama.Value);
        kama.UpdateRaw(series[13]);
        Assert.Equal(105.8557967484507703101020120m, kama.Value);
        kama.UpdateRaw(series[14]);
        Assert.Equal(106.7146508928879408121499591m, kama.Value);
    }

    [Fact]
    public void Flat_series_stays_flat_and_reset_clears()
    {
        KaufmanAdaptiveMovingAverage kama = new(5);
        for (int i = 0; i < 20; i++)
        {
            kama.UpdateRaw(50m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(50m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        kama.Reset();
        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Period_below_one_is_refused(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period));
    }
}
