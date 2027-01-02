namespace Bytex.Indicators.Tests;

public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Step_and_reset_follow_first_price_seed()
    {
        TripleExponentialMovingAverage average = new(3);
        for (int i = 1; i <= 7; i++)
        {
            average.UpdateRaw(8m);
            Assert.True(average.HasInputs);
            Assert.Equal(i >= 3, average.IsInitialized);
            Assert.Equal(8m, average.Value);
        }

        // Alpha 1/2 gives stages (12, 10, 9), then (14, 12, 10.5).
        average.UpdateRaw(16m);
        Assert.Equal(15m, average.Value);
        average.UpdateRaw(16m);
        Assert.Equal(16.5m, average.Value);
        average.Reset();
        Assert.False(average.HasInputs);
        Assert.False(average.IsInitialized);
        average.UpdateRaw(3m);
        Assert.Equal(3m, average.Value);
    }

    [Fact]
    public void Period_one_tracks_every_price()
    {
        TripleExponentialMovingAverage average = new(1);
        foreach (decimal price in new[] { 9m, 1.25m, 17m })
        {
            average.UpdateRaw(price);
            Assert.True(average.IsInitialized);
            Assert.Equal(price, average.Value);
        }
    }
}
