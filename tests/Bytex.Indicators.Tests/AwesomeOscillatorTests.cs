using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Hand-computed: fast 2, slow 4, median prices (high + low) / 2 of
// 8, 12, 16, 20, then 10.
// Bar 4: SMA2 = (16 + 20) / 2 = 18, SMA4 = (8 + 12 + 16 + 20) / 4 = 14, AO = 4.
// Bar 5: SMA2 = (20 + 10) / 2 = 15, SMA4 = (12 + 16 + 20 + 10) / 4 = 14.5, AO = 0.5.
// The close is deliberately not the median, so a close-based average fails.
public class AwesomeOscillatorTests
{
    [Fact]
    public void Values_match_hand_computed_table()
    {
        AwesomeOscillator ao = new(fastPeriod: 2, slowPeriod: 4);
        ao.Update(Make.Bar(high: 9m, low: 7m, close: 9m));    // median 8
        ao.Update(Make.Bar(high: 13m, low: 11m, close: 11m)); // median 12
        ao.Update(Make.Bar(high: 17m, low: 15m, close: 15m)); // median 16
        Assert.False(ao.IsInitialized);
        Assert.Equal(0m, ao.Value);
        ao.Update(Make.Bar(high: 21m, low: 19m, close: 19m)); // median 20
        Assert.True(ao.IsInitialized);
        Check.Close(4m, ao.Value);
        ao.Update(Make.Bar(high: 11m, low: 9m, close: 9m));   // median 10
        Check.Close(0.5m, ao.Value);
    }

    [Fact]
    public void Flat_median_reads_zero_and_defaults_initialize_on_bar_34()
    {
        AwesomeOscillator ao = new();
        for (int i = 0; i < 33; i++)
        {
            ao.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
        }

        Assert.False(ao.IsInitialized);
        ao.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
        Assert.True(ao.IsInitialized);
        Assert.Equal(0m, ao.Value);
        Assert.Equal("AO(5,34)", ao.Name);
    }

    [Fact]
    public void Raw_values_are_median_prices()
    {
        AwesomeOscillator ao = new(fastPeriod: 1, slowPeriod: 2);
        ao.UpdateRaw(10m);
        ao.UpdateRaw(14m);
        // SMA1 = 14, SMA2 = 12.
        Check.Close(2m, ao.Value);
    }

    [Fact]
    public void Invalid_periods_rejected_and_reset_forgets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AwesomeOscillator(0, 34));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AwesomeOscillator(5, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AwesomeOscillator(34, 5));
        AwesomeOscillator ao = new(fastPeriod: 2, slowPeriod: 4);
        foreach (decimal median in new[] { 8m, 12m, 16m, 20m })
        {
            ao.UpdateRaw(median);
        }

        Assert.True(ao.IsInitialized);
        ao.Reset();
        Assert.False(ao.HasInputs);
        Assert.False(ao.IsInitialized);
        Assert.Equal(0m, ao.Value);
    }
}
