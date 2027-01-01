using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Expected values derived by hand, independently of the implementation:
//   closes 100, 90, 80 with period 3: highest close 100, drawdown percents 0, -10, -20,
//   squares 0, 100, 400, mean 500/3, Ulcer = sqrt(500/3) = 12.909944487358056...
//   next close 110 is a new trailing high, so its drawdown is 0 and the stored drawdowns
//   become -10, -20, 0: same squares, same Ulcer sqrt(500/3).
public sealed class UlcerIndexTests
{
    [Fact]
    public void Matches_hand_computed_values()
    {
        UlcerIndex ulcer = new(3);
        ulcer.UpdateRaw(100m);
        Assert.False(ulcer.IsInitialized);
        ulcer.UpdateRaw(90m);
        Assert.False(ulcer.IsInitialized);
        ulcer.UpdateRaw(80m);
        Assert.True(ulcer.IsInitialized);
        Assert.Equal(12.909944487358056m, ulcer.Value, 12);

        ulcer.UpdateRaw(110m);
        Assert.Equal(12.909944487358056m, ulcer.Value, 12);
    }

    [Fact]
    public void A_window_that_never_fell_reads_zero()
    {
        UlcerIndex rising = new(3);
        rising.UpdateRaw(10m);
        rising.UpdateRaw(11m);
        rising.UpdateRaw(12m);
        Assert.Equal(0m, rising.Value);

        UlcerIndex flat = new(3);
        flat.UpdateRaw(10m);
        flat.UpdateRaw(10m);
        flat.UpdateRaw(10m);
        Assert.Equal(0m, flat.Value);
    }

    [Fact]
    public void Bars_feed_the_close()
    {
        UlcerIndex ulcer = new(3);
        ulcer.Update(Make.Bar(101m, 99m, 100m, 50m));
        ulcer.Update(Make.Bar(95m, 85m, 90m, 50m));
        ulcer.Update(Make.Bar(85m, 75m, 80m, 50m));
        Assert.Equal(12.909944487358056m, ulcer.Value, 12);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        UlcerIndex ulcer = new(2);
        ulcer.UpdateRaw(100m);
        ulcer.UpdateRaw(50m);
        Assert.True(ulcer.IsInitialized);
        ulcer.Reset();
        Assert.False(ulcer.IsInitialized);
        Assert.Equal(0m, ulcer.Value);
        ulcer.UpdateRaw(100m);
        Assert.False(ulcer.IsInitialized);
    }

    [Fact]
    public void Period_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UlcerIndex(0));
    }
}
