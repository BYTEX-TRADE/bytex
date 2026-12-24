using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class VortexIndicatorTests
{
    // Independent pure-reference implementation using exact decimal sums over the last N transitions.
    private static (decimal?[] PlusVi, decimal?[] MinusVi) ReferenceVortex(Ohlcv[] bars, int period)
    {
        decimal?[] plusOut = new decimal?[bars.Length];
        decimal?[] minusOut = new decimal?[bars.Length];

        List<decimal> pvm = new();
        List<decimal> mvm = new();
        List<decimal> trs = new();

        for (int i = 1; i < bars.Length; i++)
        {
            decimal h = bars[i].High, l = bars[i].Low;
            decimal ph = bars[i - 1].High, pl = bars[i - 1].Low, pc = bars[i - 1].Close;

            pvm.Add(Math.Abs(h - pl));
            mvm.Add(Math.Abs(l - ph));
            trs.Add(Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc))));

            if (pvm.Count >= period)
            {
                decimal sumP = 0m, sumM = 0m, sumT = 0m;
                for (int j = pvm.Count - period; j < pvm.Count; j++)
                {
                    sumP += pvm[j];
                    sumM += mvm[j];
                    sumT += trs[j];
                }

                plusOut[i] = sumT == 0m ? 0m : sumP / sumT;
                minusOut[i] = sumT == 0m ? 0m : sumM / sumT;
            }
        }

        return (plusOut, minusOut);
    }

    [Fact]
    public void Two_transition_hand_calculated_example_matches_exact_ratios()
    {
        // Spec reference: (high, low, close) = (10,8,9), (12,9,11), (13,10,12)
        // Transition 1: +VM = |12-8| = 4, -VM = |9-10| = 1, TR = max(3, 3, 0) = 3
        // Transition 2: +VM = |13-9| = 4, -VM = |10-12| = 2, TR = max(3, 2, 1) = 3
        // Sums: sum(+VM)=8, sum(-VM)=3, sum(TR)=6 => +VI = 8/6, -VI = 3/6
        VortexIndicator vi = new(period: 2);

        vi.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vi.HasInputs);
        Assert.False(vi.IsInitialized);
        Assert.Equal(0m, vi.PlusVi);
        Assert.Equal(0m, vi.MinusVi);

        vi.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vi.IsInitialized);

        vi.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vi.IsInitialized);
        Check.Close(8m / 6m, vi.PlusVi);
        Check.Close(3m / 6m, vi.MinusVi);
        Check.Close(5m / 6m, vi.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Matches_independent_reference_across_full_shared_series(int period)
    {
        (decimal?[] expectedPlus, decimal?[] expectedMinus) = ReferenceVortex(Series.Bars, period);
        VortexIndicator vi = new(period);
        int compared = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vi.Update(Make.Bar(Series.Bars[i]));
            if (expectedPlus[i] is { } ep)
            {
                Assert.True(vi.IsInitialized);
                Check.Close(ep, vi.PlusVi, because: $"+VI at index {i}, period {period}");
                Check.Close(expectedMinus[i]!.Value, vi.MinusVi, because: $"-VI at index {i}, period {period}");
                Check.Close(ep - expectedMinus[i]!.Value, vi.Value, because: $"spread at index {i}, period {period}");
                compared++;
            }
            else
            {
                Assert.False(vi.IsInitialized);
            }
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Fact]
    public void Zero_true_range_flat_bars_do_not_divide_by_zero()
    {
        VortexIndicator vi = new(period: 3);

        for (int i = 0; i < 6; i++)
        {
            vi.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(vi.IsInitialized);
        Assert.Equal(0m, vi.PlusVi);
        Assert.Equal(0m, vi.MinusVi);
        Assert.Equal(0m, vi.Value);
    }

    [Fact]
    public void Monotonic_uptrend_has_plus_vi_greater_than_minus_vi_and_vice_versa()
    {
        VortexIndicator up = new(period: 4);
        VortexIndicator down = new(period: 4);

        for (int i = 0; i < 10; i++)
        {
            up.Update(Make.Bar(high: 102m + i * 3m, low: 98m + i * 3m, close: 101m + i * 3m));
            down.Update(Make.Bar(high: 202m - i * 3m, low: 198m - i * 3m, close: 199m - i * 3m));
        }

        Assert.True(up.IsInitialized && down.IsInitialized);
        Assert.True(up.PlusVi > up.MinusVi, $"Expected +VI ({up.PlusVi}) > -VI ({up.MinusVi}) in uptrend");
        Assert.True(down.MinusVi > down.PlusVi, $"Expected -VI ({down.MinusVi}) > +VI ({down.PlusVi}) in downtrend");
    }

    [Fact]
    public void Reset_restores_clean_state_and_reproduces_identical_outputs()
    {
        VortexIndicator vi = new(period: 5);
        foreach (var b in Series.Bars.Take(15))
        {
            vi.Update(Make.Bar(b));
        }

        decimal firstPlus = vi.PlusVi;
        decimal firstMinus = vi.MinusVi;

        vi.Reset();
        Assert.False(vi.HasInputs);
        Assert.False(vi.IsInitialized);
        Assert.Equal(0m, vi.PlusVi);
        Assert.Equal(0m, vi.MinusVi);

        foreach (var b in Series.Bars.Take(15))
        {
            vi.Update(Make.Bar(b));
        }

        Assert.Equal(firstPlus, vi.PlusVi);
        Assert.Equal(firstMinus, vi.MinusVi);
    }

    [Fact]
    public void Factory_creates_vortex_with_default_and_custom_period()
    {
        BuiltinIndicatorFactory factory = new();

        var def = Assert.IsType<VortexIndicator>(factory.Create("VORTEX", new Dictionary<string, string>()));
        Assert.Equal("VORTEX(14)", def.Name);

        var custom = Assert.IsType<VortexIndicator>(factory.Create("vortex", new Dictionary<string, string> { ["period"] = "21" }));
        Assert.Equal("VORTEX(21)", custom.Name);
    }
}
