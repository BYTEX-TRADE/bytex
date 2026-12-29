using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex (Botes & Siepman): over the last N bar-to-bar transitions,
// Plus = sum |high - previous low| / sum true range,
// Minus = sum |low - previous high| / sum true range,
// true range = max(high-low, |high-previous close|, |low-previous close|).
public class VortexIndicatorTests
{
    [Fact]
    public void Starter_vector_matches_hand_computation()
    {
        // Bars (high, low, close): (10,8,9), (12,9,11), (13,10,12), period 2.
        // Transition 1: plus |12-8|=4, minus |9-10|=1, TR max(3,|12-9|,|9-9|)=3.
        // Transition 2: plus |13-9|=4, minus |10-12|=2, TR max(3,|13-11|,|10-11|)=3.
        // Sums: plus 8, minus 3, TR 6 -> Plus 8/6, Minus 3/6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);
        Check.Close(4m / 3m, vortex.Plus);
        Check.Close(1m / 3m, vortex.Minus);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }

    [Fact]
    public void Window_evicts_old_transitions()
    {
        // Period 2, continuing the starter vector with a falling bar (11,9,10):
        // transition 3: plus |11-10|=1, minus |9-13|=4, TR max(2,|11-12|,|9-12|)=3.
        // Window holds transitions 2+3: plus 4+1=5, minus 2+4=6, TR 3+3=6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        vortex.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Check.Close(5m / 6m, vortex.Plus);
        Check.Close(1m, vortex.Minus);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_naive_reference_on_bar_series(int period)
    {
        VortexIndicator vortex = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i >= period, vortex.IsInitialized);
            if (i >= 1)
            {
                (decimal plus, decimal minus) = Reference(Series.Bars, i, period);
                Check.Close(plus, vortex.Plus, because: $"plus, index {i}");
                Check.Close(minus, vortex.Minus, because: $"minus, index {i}");
            }
        }

        // From-scratch recomputation over the transitions ending at index i.
        static (decimal, decimal) Reference(Ohlcv[] bars, int i, int period)
        {
            decimal plus = 0m, minus = 0m, range = 0m;
            for (int j = Math.Max(1, i - period + 1); j <= i; j++)
            {
                plus += Math.Abs(bars[j].High - bars[j - 1].Low);
                minus += Math.Abs(bars[j].Low - bars[j - 1].High);
                range += Math.Max(
                    bars[j].High - bars[j].Low,
                    Math.Max(
                        Math.Abs(bars[j].High - bars[j - 1].Close),
                        Math.Abs(bars[j].Low - bars[j - 1].Close)));
            }

            return range == 0m ? (0m, 0m) : (plus / range, minus / range);
        }
    }

    [Fact]
    public void Flat_series_reports_zero_lines()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 6; i++)
        {
            vortex.UpdateRaw(10m);
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);
    }

    [Fact]
    public void Rising_series_plus_dominates_and_falling_series_minus_dominates()
    {
        VortexIndicator rising = new(4);
        VortexIndicator falling = new(4);
        for (int i = 0; i < 10; i++)
        {
            rising.UpdateRaw(100m + i);
            falling.UpdateRaw(100m - i);
        }

        Assert.True(rising.Plus > rising.Minus);
        Assert.True(falling.Minus > falling.Plus);
    }

    [Fact]
    public void Reset_restores_fresh_state()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }

    [Fact]
    public void Period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(0));
    }

    [Fact]
    public void Factory_creates_vortex_with_period_parameter()
    {
        BuiltinIndicatorFactory factory = new();
        VortexIndicator vortex = Assert.IsType<VortexIndicator>(
            factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "2" }));
        Assert.Equal(2, vortex.Period);
        Assert.Contains("VORTEX", factory.Names);
    }
}
