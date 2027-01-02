using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-5)]
    public void Period_below_two_is_rejected(int period)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
        Assert.Equal("period", ex.ParamName);
    }

    [Fact]
    public void Perfect_linear_trend_yields_zero()
    {
        // Period = 4:
        // Bar 1: H=11, L=10, C=11 -> TR = 1
        // Bar 2: H=12, L=11, C=12 -> TR = max(1, |12-11|, |11-11|) = 1
        // Bar 3: H=13, L=12, C=13 -> TR = 1
        // Bar 4: H=14, L=13, C=14 -> TR = 1
        // Sum(TR) = 4, Max(H) - Min(L) = 14 - 10 = 4 => ratio = 1 => 100 * log10(1) / log10(4) = 0
        ChoppinessIndex chop = new(4);
        Assert.Equal("CHOP(4)", chop.Name);
        Assert.Equal(4, chop.Period);

        chop.Update(11m, 10m, 11m);
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(12m, 11m, 12m);
        chop.Update(13m, 12m, 13m);
        Assert.False(chop.IsInitialized);

        chop.Update(14m, 13m, 14m);
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Pure_sideways_range_yields_one_hundred()
    {
        // Period = 4: every bar has H=110, L=100, C=105 -> TR = 10
        // Sum(TR) = 40, Max(H) - Min(L) = 10 => ratio = 4 => 100 * log10(4) / log10(4) = 100
        ChoppinessIndex chop = new(4);
        for (int i = 0; i < 4; i++)
        {
            chop.Update(Make.Bar(110m, 100m, 105m));
        }

        Assert.True(chop.IsInitialized);
        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void Exact_ratio_two_over_period_four_yields_fifty()
    {
        // Hand-calculated:
        // Bar 1: H=104, L=100, C=103 -> TR = 4
        // Bar 2: H=106, L=102, C=105 -> TR = max(4, |106-103|=3, |102-103|=1) = 4
        // Bar 3: H=108, L=104, C=106 -> TR = max(4, |108-105|=3, |104-105|=1) = 4
        // Bar 4: H=108, L=104, C=105 -> TR = max(4, |108-106|=2, |104-106|=2) = 4
        // Sum(TR) = 16, Max(H) - Min(L) = 108 - 100 = 8 => ratio = 2
        // CHOP = 100 * log10(2) / log10(4) = 50 exactly.
        ChoppinessIndex chop = new(4);
        chop.Update(104m, 100m, 103m);
        chop.Update(106m, 102m, 105m);
        chop.Update(108m, 104m, 106m);
        chop.Update(108m, 104m, 105m);

        Assert.True(chop.IsInitialized);
        Check.Close(50m, chop.Value);
    }

    [Fact]
    public void Hand_calculated_gap_and_rolling_window_eviction()
    {
        // Period = 3:
        // Bar 1: H=102, L=100, C=101 -> TR = 2
        // Bar 2: H=105, L=103, C=104 -> TR = max(2, |105-101|=4, |103-101|=2) = 4 (gap up)
        // Bar 3: H=106, L=102, C=103 -> TR = max(4, |106-104|=2, |102-104|=2) = 4
        //   Window [1..3]: Sum(TR) = 10, Max(H) = 106, Min(L) = 100, Range = 6
        //   Expected = 100 * log10(10 / 6) / log10(3) = 46.497352071792716...
        // Bar 4: H=104, L=101, C=102 -> TR = max(3, |104-103|=1, |101-103|=2) = 3
        //   Window [2..4]: Sum(TR) = 4 + 4 + 3 = 11, Max(H) = 106, Min(L) = 101, Range = 5
        //   Expected = 100 * log10(11 / 5) / log10(3) = 71.7684817926211...
        ChoppinessIndex chop = new(3);
        chop.Update(102m, 100m, 101m);
        chop.Update(105m, 103m, 104m);
        Assert.False(chop.IsInitialized);

        chop.Update(106m, 102m, 103m);
        Assert.True(chop.IsInitialized);
        Check.Close(46.497352071792716m, chop.Value, 1e-9m);

        chop.Update(104m, 101m, 102m);
        Check.Close(71.7684817926211m, chop.Value, 1e-9m);
    }

    [Fact]
    public void Flat_bars_with_zero_range_return_zero_safely()
    {
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(100m);
        chop.UpdateRaw(100m);
        chop.UpdateRaw(100m);

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ChoppinessIndex chop = new(3);
        (decimal H, decimal L, decimal C)[] bars =
        [
            (102m, 100m, 101m),
            (105m, 103m, 104m),
            (106m, 102m, 103m),
            (104m, 101m, 102m),
        ];

        decimal[] first = new decimal[bars.Length];
        for (int i = 0; i < bars.Length; i++)
        {
            chop.Update(bars[i].H, bars[i].L, bars[i].C);
            first[i] = chop.Value;
        }

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        for (int i = 0; i < bars.Length; i++)
        {
            chop.Update(bars[i].H, bars[i].L, bars[i].C);
            Assert.Equal(first[i], chop.Value);
        }
    }

    [Fact]
    public void Default_fourteen_period_matches_independent_reference()
    {
        // 15 realistic OHLC bars cross-checked against 100 * log10(sum(TR, 14) / (max(H, 14) - min(L, 14))) / log10(14):
        // Bar 14 (index 13): sum(TR) = 39.0, max(H)-min(L) = 110.4 - 99.5 = 10.9 => 48.305083886919...
        // Bar 15 (index 14): sum(TR) = 38.7, max(H)-min(L) = 111.2 - 99.8 = 11.4 => 46.312985736216...
        (decimal H, decimal L, decimal C)[] bars =
        [
            (102.5m, 99.5m, 101.2m),
            (103.8m, 100.9m, 103.1m),
            (104.2m, 101.5m, 102.0m),
            (103.0m, 100.2m, 100.8m),
            (102.4m, 99.8m, 101.9m),
            (105.0m, 101.7m, 104.6m),
            (106.5m, 103.9m, 105.8m),
            (107.2m, 104.8m, 106.1m),
            (106.8m, 104.0m, 104.5m),
            (105.5m, 103.2m, 104.9m),
            (107.9m, 104.6m, 107.4m),
            (109.1m, 106.8m, 108.5m),
            (108.7m, 106.2m, 107.0m),
            (110.4m, 106.9m, 109.8m),
            (111.2m, 108.5m, 110.6m),
        ];

        ChoppinessIndex chop = new();
        Assert.Equal("CHOP(14)", chop.Name);
        Assert.Equal(ChoppinessIndex.DefaultPeriod, chop.Period);

        for (int i = 0; i < 13; i++)
        {
            chop.Update(bars[i].H, bars[i].L, bars[i].C);
            Assert.False(chop.IsInitialized);
        }

        chop.Update(bars[13].H, bars[13].L, bars[13].C);
        Assert.True(chop.IsInitialized);
        Check.Close(48.305083886919m, chop.Value, 1e-9m);

        chop.Update(bars[14].H, bars[14].L, bars[14].C);
        Check.Close(46.312985736216m, chop.Value, 1e-9m);
    }

    [Fact]
    public void Ten_thousand_bar_stream_remains_bounded_and_deterministic()
    {
        ChoppinessIndex a = new(14);
        ChoppinessIndex b = new(14);

        decimal price = 50_000m;
        for (int i = 0; i < 10_000; i++)
        {
            // Deterministic pseudo-random oscillation with occasional trend legs.
            decimal delta = ((i * 37) % 101 - 50) * 0.5m + (i % 500 < 250 ? 2m : -2m);
            decimal next = Math.Max(100m, price + delta);
            decimal high = Math.Max(price, next) + 15m;
            decimal low = Math.Min(price, next) - 15m;
            a.Update(high, low, next);
            b.Update(high, low, next);
            price = next;

            Assert.Equal(a.Value, b.Value);
            if (a.IsInitialized)
            {
                Assert.InRange(a.Value, 0m, 100m);
            }
        }
    }
}
