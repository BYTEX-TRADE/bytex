using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index = 100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period).
// True range uses the previous close; the first bar contributes its high-low range.
public class ChoppinessIndexTests
{
    [Fact]
    public void Straight_line_travel_reads_zero()
    {
        // Period 2, bars (2,1,2), (3,2,3): true ranges 1 and max(1, |3-2|, |2-2|) = 1,
        // sum 2; highest high - lowest low = 3 - 1 = 2; ratio 1, log10(1) = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value, tolerance: 0.000000000001m);
    }

    [Fact]
    public void Churning_inside_the_range_reads_one_hundred()
    {
        // Two repetitions of (2,0,1): true ranges 2 and max(2, |2-1|, |0-1|) = 2, sum 4;
        // range 2 - 0 = 2; ratio 2, and 100 * log10(2) / log10(2) = 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Check.Close(100m, chop.Value, tolerance: 0.000000000001m);
    }

    [Fact]
    public void Zero_price_range_reads_one_hundred()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Window_slides_and_reset_clears_state()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Check.Close(0m, chop.Value, tolerance: 0.000000000001m);

        // Third bar replaces the first: window (3,2,3), (3,2,3), true ranges 1 and 1,
        // range 3 - 2 = 1, ratio 2, so the reading jumps to 100.
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Check.Close(100m, chop.Value, tolerance: 0.000000000001m);

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Period_below_two_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1));
    }

    [Fact]
    public void Factory_creates_it_by_key()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Contains("CHOP", factory.Names);
        Assert.IsType<ChoppinessIndex>(factory.Create("CHOP", new Dictionary<string, string>()));
    }
}
