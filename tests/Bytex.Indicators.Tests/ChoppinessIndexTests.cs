// CHOP = 100 * log10(sum of true ranges / price range) / log10(period).
namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    [Fact]
    public void A_trending_market_has_zero_choppiness()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(2m, 1m, 2m);
        chop.Update(3m, 2m, 3m);

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_choppy_market_has_one_hundred_choppiness()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(2m, 0m, 1m);
        chop.Update(2m, 0m, 1m);

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void It_initializes_after_the_required_number_of_bars()
    {
        ChoppinessIndex chop = new(3);

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);

        chop.Update(10m, 8m, 9m);
        chop.Update(11m, 9m, 10m);

        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);

        chop.Update(12m, 10m, 11m);

        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void A_flat_market_returns_zero()
    {
        ChoppinessIndex chop = new(3);

        for (int i = 0; i < 5; i++)
        {
            chop.Update(10m, 10m, 10m);
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Invalid_periods_are_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_clears_the_indicator()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(2m, 0m, 1m);
        chop.Update(2m, 0m, 1m);

        Assert.Equal(100m, chop.Value);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(2m, 1m, 2m);
        chop.Update(3m, 2m, 3m);

        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void True_range_accounts_for_price_gaps()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(10m, 8m, 9m);
        chop.Update(15m, 13m, 14m);

        // TR sum = 2 + 6 = 8; highest high - lowest low = 7.
        decimal expected = (decimal)(
            100.0 * Math.Log10(8.0 / 7.0) / Math.Log10(2.0));

        Assert.InRange(Math.Abs(chop.Value - expected), 0m, 0.00000001m);
    }

    [Fact]
    public void The_rolling_window_discards_old_bars()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(2m, 0m, 1m);
        chop.Update(2m, 0m, 1m);
        chop.Update(3m, 2m, 3m);
        chop.Update(4m, 3m, 4m);
        chop.Update(5m, 4m, 5m);

        Assert.Equal(0m, chop.Value);
    }
}

