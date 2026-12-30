using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    // Reference values computed independently using Python decimal.Decimal (50 digits precision).
    private static readonly (decimal High, decimal Low, decimal Close)[] GoldenBars =
    [
        (102m, 99m, 100m),
        (104m, 100m, 103m),
        (107m, 102m, 106m),
        (111m, 105m, 110m),
        (115m, 109m, 114m),
        (118m, 113m, 117m),
        (117m, 112m, 113m),
        (115m, 111m, 114m),
        (114m, 110m, 111m),
        (113m, 109m, 112m),
        (112m, 108m, 109m),
        (111m, 108m, 110m),
        (112m, 109m, 110m),
        (111m, 109m, 110m),
        (120m, 116m, 119m), // gap up
        (121m, 117m, 118m),
        (119m, 116m, 117m),
        (118m, 115m, 116m),
        (117m, 114m, 115m),
        (116m, 113m, 114m),
    ];

    private static readonly (int Index, decimal Expected)[] PythonDecimalExpected =
    [
        (13, 42.28797983493137059280m),
        (14, 44.66197013285343065623m),
        (15, 46.60559196372242701057m),
        (16, 51.93316525456306891785m),
        (17, 57.95232970492272500197m),
        (18, 56.00870787405372864762m),
        (19, 54.65526692370929334104m),
    ];

    [Fact]
    public void Matches_independent_python_50_digit_decimal_reference()
    {
        ChoppinessIndex chop = new(14);
        int cursor = 0;

        for (int i = 0; i < GoldenBars.Length; i++)
        {
            (decimal h, decimal l, decimal c) = GoldenBars[i];
            chop.Update(Make.Bar(h, l, c));

            if (i < 13)
            {
                Assert.False(chop.IsInitialized);
                Assert.Equal(0m, chop.Value);
            }
            else
            {
                Assert.True(chop.IsInitialized);
                Assert.Equal(PythonDecimalExpected[cursor].Index, i);
                Check.Close(PythonDecimalExpected[cursor].Expected, chop.Value, 0.0000000001m);
                cursor++;
            }
        }

        Assert.Equal(PythonDecimalExpected.Length, cursor);
    }

    [Fact]
    public void Matches_textbook_reference_bar_for_bar_on_shared_series()
    {
        const int period = 14;
        ChoppinessIndex chop = new(period);
        decimal?[] expected = Reference.ChoppinessIndex(Series.Bars, period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            if (expected[i] is null)
            {
                Assert.False(chop.IsInitialized);
            }
            else
            {
                Assert.True(chop.IsInitialized);
                Check.Close(expected[i]!.Value, chop.Value, 0.00000001m);
            }
        }
    }

    [Fact]
    public void Strong_monotonic_trend_scores_low_and_sideways_chop_scores_high()
    {
        ChoppinessIndex trending = new(10);
        for (int i = 0; i < 10; i++)
        {
            decimal open = 100m + i * 2m;
            trending.Update(open + 2m, open, open + 2m);
        }

        Assert.True(trending.IsInitialized);
        Assert.True(trending.Value < 1m, $"Expected near-zero CHOP on seamless uptrend, got {trending.Value}");

        ChoppinessIndex choppy = new(14);
        for (int i = 0; i < 14; i++)
        {
            decimal close = i % 2 == 0 ? 105m : 95m;
            choppy.Update(105m, 95m, close);
        }

        Assert.True(choppy.IsInitialized);
        Assert.True(choppy.Value > 61.8m, $"Expected choppy reading > 61.8, got {choppy.Value}");
    }

    [Fact]
    public void Flat_zero_range_window_reports_100()
    {
        ChoppinessIndex chop = new(5);
        for (int i = 0; i < 5; i++)
        {
            chop.UpdateRaw(42m);
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Rejects_period_below_two()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(-5));
    }

    [Fact]
    public void Reset_replays_identically()
    {
        ChoppinessIndex chop = new(5);
        List<decimal> first = [];
        for (int i = 0; i < GoldenBars.Length; i++)
        {
            (decimal h, decimal l, decimal c) = GoldenBars[i];
            chop.Update(h, l, c);
            first.Add(chop.Value);
        }

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        for (int i = 0; i < GoldenBars.Length; i++)
        {
            (decimal h, decimal l, decimal c) = GoldenBars[i];
            chop.Update(h, l, c);
            Assert.Equal(first[i], chop.Value);
        }
    }
}
