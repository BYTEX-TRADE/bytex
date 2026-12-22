using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum of true ranges / (highest high - lowest low)) / log10(period).
// A clean trend spends its range once, so the ratio is near 1 and CHOP near 0;
// a sideways market re-spends the same range every bar, ratio near the period,
// CHOP near 100.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_perfect_trend_reads_near_zero()
    {
        // Ten bars each rising exactly 1 with no overlap: sum TR = 10,
        // highest high - lowest low = 10, ratio 1, log10(1) = 0.
        ChoppinessIndex chop = new(10);
        for (int i = 0; i < 10; i++)
        {
            chop.Update(Make.Bar(high: 101m + i, low: 100m + i, close: 101m + i));
        }

        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value, 0.000001m);
    }

    [Fact]
    public void A_flat_market_reads_one_hundred()
    {
        // Every bar spans the same 100-101 range: sum TR = 10, range = 1,
        // ratio 10, log10(10)/log10(10) = 1.
        ChoppinessIndex chop = new(10);
        for (int i = 0; i < 10; i++)
        {
            chop.Update(Make.Bar(high: 101m, low: 100m, close: 100.5m));
        }

        Check.Close(100m, chop.Value, 0.000001m);
    }

    [Fact]
    public void Values_match_the_naive_reference_on_the_bar_series()
    {
        const int period = 14;
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i + 1 >= period, chop.IsInitialized);
            if (chop.IsInitialized)
            {
                decimal sumTr = 0m;
                decimal highest = decimal.MinValue;
                decimal lowest = decimal.MaxValue;
                for (int j = i - period + 1; j <= i; j++)
                {
                    Ohlcv bar = Series.Bars[j];
                    decimal tr = bar.High - bar.Low;
                    if (j > 0)
                    {
                        decimal prevClose = Series.Bars[j - 1].Close;
                        tr = Math.Max(tr, Math.Max(Math.Abs(bar.High - prevClose), Math.Abs(bar.Low - prevClose)));
                    }

                    sumTr += tr;
                    highest = Math.Max(highest, bar.High);
                    lowest = Math.Min(lowest, bar.Low);
                }

                decimal expected = 100m * DecimalMath.Log10(sumTr / (highest - lowest)) / DecimalMath.Log10(period);
                Check.Close(expected, chop.Value, 0.000001m, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_gap_into_the_window_reads_above_one_hundred_uncapped()
    {
        // Previous close 13, then a 10-11 window: true ranges 1 and 3 sum to
        // 4 over a range of 1, ratio 4, log10(4)/log10(2) = 2, so the
        // formula gives 200. There is no cap at 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 13m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));

        Check.Close(200m, chop.Value, 0.000001m);
    }

    [Fact]
    public void A_zero_range_window_reads_one_hundred_by_policy()
    {
        // Every bar at one price: highest high - lowest low is zero, and
        // the documented policy is to read 100 rather than divide by it.
        ChoppinessIndex chop = new(4);
        for (int i = 0; i < 4; i++)
        {
            chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.True(chop.IsInitialized);
        Check.Close(100m, chop.Value, 0.000001m);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar_and_resets()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);
        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.False(chop.IsInitialized, $"after {i} bars");
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Period_below_two_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(0));
    }

    [Fact]
    public void Factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Contains("CHOP", factory.Names);
        IIndicator indicator = factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "21" });
        ChoppinessIndex chop = Assert.IsType<ChoppinessIndex>(indicator);
        Assert.Equal(21, chop.Period);
    }
}
