using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex indicator (Botes & Siepman, 2010):
// +VM_t = |High_t - Low_{t-1}|
// -VM_t = |Low_t - High_{t-1}|
// TR_t  = max(High_t - Low_t, |High_t - Close_{t-1}|, |Low_t - Close_{t-1}|)
// +VI   = sum(+VM, N) / sum(TR, N)
// -VI   = sum(-VM, N) / sum(TR, N)
// Value = +VI - -VI
public class VortexIndicatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3 (first value on bar index 3, i.e., the 4th bar):
        // Bar 0: H=10, L=8,  C=9
        // Bar 1: H=12, L=9,  C=11 -> +VM=|12-8|=4,  -VM=|9-10|=1,  TR=max(3, |12-9|=3, |9-9|=0)=3
        // Bar 2: H=13, L=10, C=12 -> +VM=|13-9|=4,  -VM=|10-12|=2, TR=max(3, |13-11|=2, |10-11|=1)=3
        // Bar 3: H=15, L=11, C=14 -> +VM=|15-10|=5, -VM=|11-13|=2, TR=max(4, |15-12|=3, |11-12|=1)=4
        //   Window [1..3]: sum(+VM)=13, sum(-VM)=5, sum(TR)=10 -> +VI=1.3, -VI=0.5, Value=0.8
        // Bar 4: H=14, L=9,  C=10 -> +VM=|14-11|=3, -VM=|9-15|=6,  TR=max(5, |14-14|=0, |9-14|=5)=5
        //   Window [2..4]: sum(+VM)=12, sum(-VM)=10, sum(TR)=12 -> +VI=1.0, -VI=10/12, Value=2/12
        VortexIndicator vortex = new(3);

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 15m, low: 11m, close: 14m));
        Assert.True(vortex.IsInitialized);
        Assert.Equal(1.3m, vortex.PlusVi);
        Assert.Equal(0.5m, vortex.MinusVi);
        Assert.Equal(0.8m, vortex.Value);

        vortex.Update(Make.Bar(high: 14m, low: 9m, close: 10m));
        Assert.Equal(1m, vortex.PlusVi);
        Check.Close(10m / 12m, vortex.MinusVi, because: "bar 4 -VI");
        Check.Close(2m / 12m, vortex.Value, because: "bar 4 spread");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_an_independent_reference_on_the_bar_series(int period)
    {
        (decimal?[] expectedPlus, decimal?[] expectedMinus) = IndependentVortex(Series.Bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expectedPlus[i].HasValue, vortex.IsInitialized);
            if (expectedPlus[i] is { } plus)
            {
                decimal minus = expectedMinus[i]!.Value;
                Check.Close(plus, vortex.PlusVi, because: $"+VI, period {period}, index {i}");
                Check.Close(minus, vortex.MinusVi, because: $"-VI, period {period}, index {i}");
                Check.Close(plus - minus, vortex.Value, because: $"spread, period {period}, index {i}");
            }
        }
    }

    [Fact]
    public void Uptrend_has_positive_spread_and_downtrend_has_negative_spread()
    {
        VortexIndicator up = new(5);
        VortexIndicator down = new(5);

        for (int i = 0; i < 10; i++)
        {
            decimal baseUp = 100m + (i * 4m);
            up.Update(Make.Bar(high: baseUp + 2m, low: baseUp - 1m, close: baseUp + 1m));

            decimal baseDown = 200m - (i * 4m);
            down.Update(Make.Bar(high: baseDown + 1m, low: baseDown - 2m, close: baseDown - 1m));
        }

        Assert.True(up.IsInitialized);
        Assert.True(up.PlusVi > up.MinusVi);
        Assert.True(up.Value > 0m);

        Assert.True(down.IsInitialized);
        Assert.True(down.MinusVi > down.PlusVi);
        Assert.True(down.Value < 0m);
    }

    [Fact]
    public void Flat_bars_with_zero_true_range_produce_zero_without_dividing_by_zero()
    {
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
        Assert.Equal(0m, vortex.Value);
    }

    [Fact]
    public void Refuses_raw_values_quotes_and_trades()
    {
        VortexIndicator vortex = new(14);

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(100m)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 12; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
        }

        (decimal plus, decimal minus, decimal spread) first = (vortex.PlusVi, vortex.MinusVi, vortex.Value);

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        for (int i = 0; i < 12; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
        }

        Assert.Equal(first, (vortex.PlusVi, vortex.MinusVi, vortex.Value));
    }

    /// <summary>
    /// Plain, independent O(n * period) reference implementation directly from Botes &amp; Siepman's formulas.
    /// </summary>
    private static (decimal?[] PlusVi, decimal?[] MinusVi) IndependentVortex(Ohlcv[] bars, int period)
    {
        decimal?[] plusVi = new decimal?[bars.Length];
        decimal?[] minusVi = new decimal?[bars.Length];
        decimal[] vmPlus = new decimal[bars.Length];
        decimal[] vmMinus = new decimal[bars.Length];
        decimal[] tr = new decimal[bars.Length];

        for (int i = 1; i < bars.Length; i++)
        {
            vmPlus[i] = Math.Abs(bars[i].High - bars[i - 1].Low);
            vmMinus[i] = Math.Abs(bars[i].Low - bars[i - 1].High);
            tr[i] = Math.Max(
                bars[i].High - bars[i].Low,
                Math.Max(Math.Abs(bars[i].High - bars[i - 1].Close), Math.Abs(bars[i].Low - bars[i - 1].Close)));

            if (i < period)
            {
                continue;
            }

            decimal sumPlus = 0m;
            decimal sumMinus = 0m;
            decimal sumTr = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                sumPlus += vmPlus[j];
                sumMinus += vmMinus[j];
                sumTr += tr[j];
            }

            plusVi[i] = sumTr == 0m ? 0m : sumPlus / sumTr;
            minusVi[i] = sumTr == 0m ? 0m : sumMinus / sumTr;
        }

        return (plusVi, minusVi);
    }
}
