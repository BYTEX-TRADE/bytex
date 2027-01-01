using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP(n) = 100 * log10(sum(TR over n bars) / (HH(n) - LL(n))) / log10(n).
// Expected values below are worked out by hand from that definition, or by a plain
// from-scratch reference in this file that recomputes the window on every bar.
public class ChoppinessIndexTests
{
    [Fact]
    public void The_published_period_two_examples_give_zero_and_one_hundred()
    {
        // (2,1,2), (3,2,3): TR = 1, max(1, |3-2|, |2-2|) = 1; sum TR = 2; HH - LL = 3 - 1 = 2.
        // ratio = 1, log10(1) = 0, so CHOP = 0.
        ChoppinessIndex trend = new(2);
        trend.Update(2m, 1m, 2m);
        trend.Update(3m, 2m, 3m);
        Check.Close(0m, trend.Value, 0.0000000001m);
        Assert.True(trend.IsInitialized);

        // (2,0,1), (2,0,1): TR = 2, max(2, |2-1|, |0-1|) = 2; sum TR = 4; HH - LL = 2 - 0 = 2.
        // ratio = 2 = period, so CHOP = 100.
        ChoppinessIndex chop = new(2);
        chop.Update(2m, 0m, 1m);
        chop.Update(2m, 0m, 1m);
        Check.Close(100m, chop.Value, 0.0000000001m);
    }

    [Fact]
    public void Period_three_matches_a_hand_computed_value()
    {
        // bars: (10,8,9) (12,9,11) (11,7,8)
        // TR1 = 10-8 = 2 (first bar)
        // TR2 = max(3, |12-9|, |9-9|) = 3
        // TR3 = max(4, |11-11|, |7-11|) = 4
        // sum TR = 9; HH = 12; LL = 7; range = 5; ratio = 1.8
        // CHOP = 100 * log10(1.8) / log10(3) = 100 * 0.25527250510330607 / 0.47712125471966244
        //      = 53.50264792820728
        ChoppinessIndex chop = new(3);
        chop.Update(10m, 8m, 9m);
        Assert.False(chop.IsInitialized);
        chop.Update(12m, 9m, 11m);
        Assert.False(chop.IsInitialized);
        chop.Update(11m, 7m, 8m);
        Assert.True(chop.IsInitialized);
        Check.Close(53.50264792820728m, chop.Value, 0.0000001m);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_a_from_scratch_reference_on_the_bar_series(int period)
    {
        ChoppinessIndex chop = new(period);
        List<(decimal H, decimal L, decimal C)> seen = [];
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            var b = Series.Bars[i];
            chop.Update(Make.Bar(b));
            seen.Add((b.High, b.Low, b.Close));
            Assert.Equal(i + 1 >= period, chop.IsInitialized);
            if (seen.Count >= 2)
            {
                Check.Close(ReferenceChop(seen, period), chop.Value, 0.0000001m, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_flat_window_reports_fifty_and_a_gap_is_clamped_to_one_hundred()
    {
        ChoppinessIndex flat = new(3);
        for (int i = 0; i < 3; i++)
        {
            flat.Update(5m, 5m, 5m);
        }

        Assert.Equal(50m, flat.Value);

        // Window of the last two bars after a collapse: bar (10,9,9.5), then (1,0.5,0.8), (1,0.5,0.8).
        // TR of (1,0.5,0.8) after 9.5 = max(0.5, |1-9.5|, |0.5-9.5|) = 9; next TR = 0.5.
        // sum = 9.5; range = 1 - 0.5 = 0.5; ratio = 19 > period 2, so the raw value exceeds 100 and is clamped.
        ChoppinessIndex gap = new(2);
        gap.Update(10m, 9m, 9.5m);
        gap.Update(1m, 0.5m, 0.8m);
        gap.Update(1m, 0.5m, 0.8m);
        Assert.Equal(100m, gap.Value);
    }

    [Fact]
    public void Periods_below_two_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(0));
    }

    [Fact]
    public void Reset_clears_the_window_and_a_replay_matches()
    {
        ChoppinessIndex chop = new(4);
        List<decimal> first = [];
        foreach (var b in Series.Bars)
        {
            chop.Update(Make.Bar(b));
            first.Add(chop.Value);
        }

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        List<decimal> second = [];
        foreach (var b in Series.Bars)
        {
            chop.Update(Make.Bar(b));
            second.Add(chop.Value);
        }

        Assert.Equal(first, second);
    }

    [Fact]
    public void The_factory_creates_it_under_CHOP()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator created = factory.Create("chop", new Dictionary<string, string> { ["period"] = "3" });
        ChoppinessIndex chop = Assert.IsType<ChoppinessIndex>(created);
        Assert.Equal(3, chop.Period);
        Assert.IsType<ChoppinessIndex>(factory.Create("CHOP", new Dictionary<string, string>()));
    }

    // Independent reference: true ranges recomputed from the whole history, window taken explicitly.
    private static decimal ReferenceChop(List<(decimal H, decimal L, decimal C)> bars, int period)
    {
        decimal[] tr = new decimal[bars.Count];
        for (int i = 0; i < bars.Count; i++)
        {
            tr[i] = bars[i].H - bars[i].L;
            if (i > 0)
            {
                tr[i] = Math.Max(tr[i], Math.Max(Math.Abs(bars[i].H - bars[i - 1].C), Math.Abs(bars[i].L - bars[i - 1].C)));
            }
        }

        int start = Math.Max(0, bars.Count - period);
        int n = bars.Count - start;
        decimal sum = 0m, hh = decimal.MinValue, ll = decimal.MaxValue;
        for (int i = start; i < bars.Count; i++)
        {
            sum += tr[i];
            hh = Math.Max(hh, bars[i].H);
            ll = Math.Min(ll, bars[i].L);
        }

        if (hh - ll == 0m || sum <= 0m)
        {
            return 50m;
        }

        double v = 100d * Math.Log10((double)(sum / (hh - ll))) / Math.Log10(n);
        return Math.Clamp((decimal)v, 0m, 100m);
    }
}
