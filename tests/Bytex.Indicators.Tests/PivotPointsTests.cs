using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Classic floor pivots, marked from the previous bar for the bar in hand:
//   P  = (H + L + C) / 3
//   R1 = 2P - L          S1 = 2P - H
//   R2 = P + (H - L)     S2 = P - (H - L)
//   R3 = H + 2(P - L)    S3 = L - 2(H - P)
// where H, L and C are the previous bar's high, low and close.
public class PivotPointsTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Bar 1: H 110, L 90, C 100. There is no previous bar yet, so there are no levels:
        // the first bar only supplies the figures the second bar's levels are marked from.
        //   P = (110 + 90 + 100) / 3 = 100, range = 20
        //   R1 = 200 - 90 = 110        S1 = 200 - 110 = 90
        //   R2 = 100 + 20 = 120        S2 = 100 - 20 = 80
        //   R3 = 110 + 2(100 - 90) = 130   S3 = 90 - 2(110 - 100) = 70
        // Bar 2: H 120, L 100, C 110, so bar 3's levels are the same shape ten higher:
        //   P = 110, R1 = 120, S1 = 100, R2 = 130, S2 = 90, R3 = 140, S3 = 80.
        PivotPoints pivot = new();
        Assert.Equal("PIVOT", pivot.Name);

        pivot.Update(Make.Bar(high: 110m, low: 90m, close: 100m));
        Assert.True(pivot.HasInputs);
        Assert.False(pivot.IsInitialized);
        Assert.Equal(0m, pivot.Pivot);

        pivot.Update(Make.Bar(high: 120m, low: 100m, close: 110m));
        Assert.True(pivot.IsInitialized);
        Check.Close(100m, pivot.Pivot);
        Check.Close(110m, pivot.Resistance1);
        Check.Close(120m, pivot.Resistance2);
        Check.Close(130m, pivot.Resistance3);
        Check.Close(90m, pivot.Support1);
        Check.Close(80m, pivot.Support2);
        Check.Close(70m, pivot.Support3);

        pivot.Update(Make.Bar(high: 115m, low: 105m, close: 112m));
        Check.Close(110m, pivot.Pivot);
        Check.Close(120m, pivot.Resistance1);
        Check.Close(130m, pivot.Resistance2);
        Check.Close(140m, pivot.Resistance3);
        Check.Close(100m, pivot.Support1);
        Check.Close(90m, pivot.Support2);
        Check.Close(80m, pivot.Support3);
    }

    [Fact]
    public void An_asymmetric_bar_places_the_pivot_off_centre()
    {
        // H 105, L 95, C 102: P = 302 / 3 = 100.666..., range = 10.
        //   R1 = 2P - 95  = 106.333...   S1 = 2P - 105 = 96.333...
        //   R2 = P + 10   = 110.666...   S2 = P - 10   = 90.666...
        //   R3 = 105 + 2(P - 95) = 116.333...   S3 = 95 - 2(105 - P) = 86.333...
        // The close sat in the upper half of the range, so the pivot does too, and the
        // first resistance is nearer than the first support is far.
        PivotPoints pivot = new();
        pivot.Update(Make.Bar(high: 105m, low: 95m, close: 102m));
        pivot.Update(Make.Bar(high: 104m, low: 98m, close: 101m));

        decimal third = 1m / 3m;
        Check.Close(100m + 2m * third, pivot.Pivot);
        Check.Close(106m + third, pivot.Resistance1);
        Check.Close(110m + 2m * third, pivot.Resistance2);
        Check.Close(116m + third, pivot.Resistance3);
        Check.Close(96m + third, pivot.Support1);
        Check.Close(90m + 2m * third, pivot.Support2);
        Check.Close(86m + third, pivot.Support3);
    }

    [Fact]
    public void Every_bar_matches_a_naive_reference()
    {
        // The definition written out plainly over the previous row, not the class under test.
        PivotPoints pivot = new();

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            pivot.Update(Make.Bar(Series.Bars[i]));

            if (i == 0)
            {
                Assert.False(pivot.IsInitialized);
                continue;
            }

            Ohlcv previous = Series.Bars[i - 1];
            decimal p = (previous.High + previous.Low + previous.Close) / 3m;
            decimal range = previous.High - previous.Low;

            Assert.True(pivot.IsInitialized);
            Check.Close(p, pivot.Pivot, because: $"pivot, index {i}");
            Check.Close(2m * p - previous.Low, pivot.Resistance1, because: $"R1, index {i}");
            Check.Close(p + range, pivot.Resistance2, because: $"R2, index {i}");
            Check.Close(previous.High + 2m * (p - previous.Low), pivot.Resistance3, because: $"R3, index {i}");
            Check.Close(2m * p - previous.High, pivot.Support1, because: $"S1, index {i}");
            Check.Close(p - range, pivot.Support2, because: $"S2, index {i}");
            Check.Close(previous.Low - 2m * (previous.High - p), pivot.Support3, because: $"S3, index {i}");
        }
    }

    [Fact]
    public void The_current_bar_cannot_move_its_own_levels()
    {
        // A level recomputed from the bar in hand is a level price can never cross, because
        // crossing it would move it. However extreme this bar is, its levels stay the ones
        // the previous bar marked; the extreme bar only marks the next bar's.
        PivotPoints pivot = new();
        pivot.Update(Make.Bar(high: 110m, low: 90m, close: 100m));
        pivot.Update(Make.Bar(high: 1000m, low: 1m, close: 999m));

        Check.Close(100m, pivot.Pivot);
        Check.Close(130m, pivot.Resistance3);
        Check.Close(70m, pivot.Support3);

        pivot.Update(Make.Bar(high: 1000m, low: 1m, close: 999m));
        Check.Close(2000m / 3m, pivot.Pivot);
    }

    [Fact]
    public void Levels_are_ordered_and_evenly_spaced_by_the_range()
    {
        // S3 < S2 < S1 < P < R1 < R2 < R3 whenever the previous bar had a range, and the
        // outer pairs are a full range apart: R2 - S2 = 2 * range, R3 - S3 = 3 * range.
        PivotPoints pivot = new();
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            pivot.Update(Make.Bar(Series.Bars[i]));
            if (!pivot.IsInitialized)
            {
                continue;
            }

            Assert.True(pivot.Support3 < pivot.Support2);
            Assert.True(pivot.Support2 < pivot.Support1);
            Assert.True(pivot.Support1 < pivot.Pivot);
            Assert.True(pivot.Pivot < pivot.Resistance1);
            Assert.True(pivot.Resistance1 < pivot.Resistance2);
            Assert.True(pivot.Resistance2 < pivot.Resistance3);

            decimal range = Series.Bars[i - 1].High - Series.Bars[i - 1].Low;
            Check.Close(2m * range, pivot.Resistance2 - pivot.Support2);
            Check.Close(3m * range, pivot.Resistance3 - pivot.Support3);
            Check.Close(range, pivot.Resistance1 - pivot.Support1);
        }
    }

    [Fact]
    public void A_flat_previous_bar_collapses_every_level_onto_its_price()
    {
        PivotPoints pivot = new();
        pivot.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        pivot.Update(Make.Bar(high: 101m, low: 99m, close: 100m));

        Assert.Equal(100m, pivot.Pivot);
        Assert.Equal(100m, pivot.Resistance1);
        Assert.Equal(100m, pivot.Resistance2);
        Assert.Equal(100m, pivot.Resistance3);
        Assert.Equal(100m, pivot.Support1);
        Assert.Equal(100m, pivot.Support2);
        Assert.Equal(100m, pivot.Support3);
    }

    [Fact]
    public void It_refuses_what_it_cannot_measure()
    {
        // One price repeated three times is that price, with every level collapsed onto it.
        PivotPoints pivot = new();

        Assert.Throws<NotSupportedException>(() => pivot.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => pivot.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => pivot.Update(Make.Trade(100m)));
        Assert.False(pivot.HasInputs);
    }

    [Fact]
    public void Reset_forgets_the_previous_bar()
    {
        PivotPoints pivot = new();
        pivot.Update(Make.Bar(high: 110m, low: 90m, close: 100m));
        pivot.Update(Make.Bar(high: 120m, low: 100m, close: 110m));
        Assert.True(pivot.IsInitialized);

        pivot.Reset();

        Assert.False(pivot.HasInputs);
        Assert.False(pivot.IsInitialized);
        Assert.Equal(0m, pivot.Pivot);
        Assert.Equal(0m, pivot.Resistance3);
        Assert.Equal(0m, pivot.Support3);

        // The next bar is a first bar again: it supplies figures, it does not get levels
        // marked from the bar before the reset.
        pivot.Update(Make.Bar(high: 55m, low: 45m, close: 50m));
        Assert.False(pivot.IsInitialized);

        pivot.Update(Make.Bar(high: 56m, low: 46m, close: 51m));
        Assert.True(pivot.IsInitialized);
        Check.Close(50m, pivot.Pivot);
        Check.Close(65m, pivot.Resistance3);
        Check.Close(35m, pivot.Support3);
    }
}
