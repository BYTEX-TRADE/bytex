using Bytex.Core.Model.Primitives;
using System.Numerics;
using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Indicators.Tests.Support;
using Xunit;

namespace Bytex.Indicators.Tests;

public sealed class VortexIndicatorTests
{
    private const decimal Tolerance = 0.000000000001m;

    private static Bar BarOf(decimal high, decimal low, decimal close, int minute = 0) =>
        Make.Bar(high, low, close, 1m, UnixNanos.FromSeconds(60L * (minute + 1)));

    private static (decimal PlusVi, decimal MinusVi)[] Oracle((decimal H, decimal L, decimal C)[] bars, int period)
    {
        // Independent exact rational calculation with BigInteger sums over integer prices; no windows, no decimals.
        decimal[] high = bars.Select(b => b.H).ToArray();
        decimal[] low = bars.Select(b => b.L).ToArray();
        decimal[] close = bars.Select(b => b.C).ToArray();
        Assert.All(high, h => Assert.Equal(Math.Truncate(h), h));

        (decimal, decimal)[] result = new (decimal, decimal)[bars.Length];
        for (int i = 0; i < bars.Length; i++)
        {
            if (i < period)
            {
                result[i] = (0m, 0m);
                continue;
            }

            BigInteger sumTr = BigInteger.Zero;
            BigInteger sumPos = BigInteger.Zero;
            BigInteger sumNeg = BigInteger.Zero;
            for (int j = i - period + 1; j <= i; j++)
            {
                BigInteger h = (long)high[j];
                BigInteger l = (long)low[j];
                BigInteger cPrev = (long)close[j - 1];
                BigInteger hPrev = (long)high[j - 1];
                BigInteger lPrev = (long)low[j - 1];
                BigInteger tr = BigInteger.Max(h - l, BigInteger.Max(BigInteger.Abs(h - cPrev), BigInteger.Abs(l - cPrev)));
                sumTr += tr;
                sumPos += BigInteger.Abs(h - lPrev);
                sumNeg += BigInteger.Abs(l - hPrev);
            }

            result[i] = sumTr == BigInteger.Zero
                ? (0m, 0m)
                : (FractionDecimal(sumPos, sumTr), FractionDecimal(sumNeg, sumTr));
        }

        return result;
    }

    private static decimal FractionDecimal(BigInteger numerator, BigInteger denominator)
    {
        BigInteger scaled = (numerator * BigInteger.Pow(10, 21) + denominator / 2) / denominator;
        return (decimal)scaled / 1_000_000_000_000_000_000_000m;
    }

    private static (decimal H, decimal L, decimal C)[] StressBars(int count)
    {
        (decimal H, decimal L, decimal C)[] bars = new (decimal, decimal, decimal)[count];
        decimal c = 100m;
        for (int i = 0; i < count; i++)
        {
            if ((i >= 80 && i < 160) || (i >= 300 && i < 380) || i == 410 || i == 411)
            {
                // Exact flat stretches: zero range and zero gap, emptying any window of positive TR.
                bars[i] = (100m, 100m, 100m);
                c = 100m;
                continue;
            }

            decimal open = c;
            if (i >= 180 && i < 220)
            {
                // Large gaps in alternating directions well outside the previous bar's range.
                open = i % 2 == 0 ? c + 37m + (i % 7) : c - 41m - (i % 5);
            }

            decimal width = 1m + (i * 7 + i * i % 13) % 11;
            decimal close = i % 5 == 0 ? open : (i % 2 == 0 ? open + width * 0.6m : open - width * 0.7m);
            decimal high = Math.Max(open, close) + (i % 4 == 0 ? 0m : (i % 3) * 2m);
            decimal low = Math.Min(open, close) - (i % 6 == 0 ? 0m : (i % 5));
            // Keep inside/outside bar stretches explicit so narrow ranges meet distant previous lows.
            if (i >= 230 && i < 275)
            {
                decimal mid = bars[i - 1].H + bars[i - 1].L;
                high = (i % 2 == 0) ? (int)(mid / 2) - 1m : (int)(mid / 2) + 25m;
                low = (i % 2 == 0) ? (int)(mid / 2) + 1m : (int)(mid / 2) - 23m;
                close = (high + low) / 2m;
                high = Math.Floor(high);
                low = Math.Floor(low);
                close = Math.Floor(close);
            }

            high = Math.Floor(high);
            low = Math.Ceiling(low);
            close = Math.Floor(close);
            if (high < low)
            {
                high = low;
            }
            bars[i] = (high, low, close);
            c = close;
        }

        return bars;
    }

    [Fact]
    public void The_published_two_period_worked_example_matches_exactly()
    {
        VortexIndicator vortex = new(2);

        vortex.Update(BarOf(10m, 8m, 9m, 0));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);

        vortex.Update(BarOf(12m, 9m, 11m, 1));
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);

        vortex.Update(BarOf(13m, 10m, 12m, 2));
        Assert.True(vortex.IsInitialized);
        Assert.Equal(8m / 6m, vortex.PlusVi);
        Assert.Equal(3m / 6m, vortex.MinusVi);
        Assert.Equal(8m / 6m, vortex.PlusVi); // repeated reads are stable
        Assert.Equal("VORTEX(2)", vortex.Name);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-50)]
    public void Periods_below_one_are_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void The_default_period_is_fourteen_and_reported_in_the_name()
    {
        VortexIndicator vortex = new();
        Assert.Equal(14, vortex.Period);
        Assert.Equal(14, VortexIndicator.DefaultPeriod);
        Assert.Equal("VORTEX(14)", vortex.Name);
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
    }

    [Fact]
    public void Shifting_every_price_by_a_constant_leaves_both_ratios_unchanged()
    {
        VortexIndicator plain = new(7);
        VortexIndicator shifted = new(7);
        foreach ((decimal h, decimal l, decimal c) in StressBars(120))
        {
            plain.Update(h, l, c);
            shifted.Update(h + 12345m, l + 12345m, c + 12345m);
            Assert.Equal(plain.IsInitialized, shifted.IsInitialized);
            Assert.Equal(plain.PlusVi, shifted.PlusVi);
            Assert.Equal(plain.MinusVi, shifted.MinusVi);
        }

        Assert.True(plain.IsInitialized);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(39)]
    [InlineData(40)]
    public void Reference_implementation_agrees_over_the_shared_series(int period)
    {
        Ohlcv[] bars = Series.Bars;
        (decimal?[] positive, decimal?[] negative) = Reference.Vortex(bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < bars.Length; i++)
        {
            vortex.Update(bars[i].High, bars[i].Low, bars[i].Close);
            bool shouldBeReady = i >= period && positive[i].HasValue;
            Assert.Equal(shouldBeReady, vortex.IsInitialized);
            if (shouldBeReady)
            {
                Assert.True(Math.Abs(positive[i]!.Value - vortex.PlusVi) < Tolerance, $"VI+ at {i}");
                Assert.True(Math.Abs(negative[i]!.Value - vortex.MinusVi) < Tolerance, $"VI- at {i}");
            }
            else
            {
                Assert.Equal(0m, vortex.PlusVi);
                Assert.Equal(0m, vortex.MinusVi);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(14)]
    [InlineData(25)]
    [InlineData(60)]
    public void Exact_integer_oracle_agrees_bar_by_bar_over_six_hundred_stress_bars(int period)
    {
        (decimal H, decimal L, decimal C)[] bars = StressBars(600);
        (decimal PlusVi, decimal MinusVi)[] expected = Oracle(bars, period);
        VortexIndicator vortex = new(period);

        bool sawZeroTrWindow = false;
        for (int i = 0; i < bars.Length; i++)
        {
            vortex.Update(BarOf(bars[i].H, bars[i].L, bars[i].C, i));
            Assert.True(vortex.HasInputs);
            bool ready = i >= period;
            Assert.Equal(ready, vortex.IsInitialized);
            Assert.True(Math.Abs(expected[i].PlusVi - vortex.PlusVi) < Tolerance, $"bar {i} VI+: expected {expected[i].PlusVi}, got {vortex.PlusVi}");
            Assert.Equal(vortex.PlusVi - vortex.MinusVi, vortex.Value);
            Assert.True(Math.Abs(expected[i].MinusVi - vortex.MinusVi) < Tolerance, $"bar {i} VI-: expected {expected[i].MinusVi}, got {vortex.MinusVi}");
            Assert.True(vortex.PlusVi >= 0m && vortex.MinusVi >= 0m);
            if (ready && expected[i].PlusVi == 0m && expected[i].MinusVi == 0m)
            {
                sawZeroTrWindow = true;
            }
        }

        Assert.True(sawZeroTrWindow, "stress series should exercise full zero-TR windows");
    }

    [Fact]
    public void A_zero_true_range_window_recovers_without_reset_once_prices_move()
    {
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 6; i++)
        {
            vortex.Update(50m, 50m, 50m);
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);

        vortex.Update(56m, 52m, 55m);
        Assert.True(vortex.IsInitialized);
        Assert.True(vortex.PlusVi > 0m && vortex.MinusVi >= 0m);

        (decimal H, decimal L, decimal C)[] follow = [(56m, 52m, 55m), (60m, 54m, 59m), (65m, 55m, 64m), (70m, 58m, 69m), (80m, 60m, 78m)];
        foreach (var b in follow)
        {
            vortex.Update(b.H, b.L, b.C);
        }
        Assert.True(vortex.IsInitialized);
        Assert.True(vortex.PlusVi > vortex.MinusVi);
    }

    [Fact]
    public void Period_one_needs_two_bars_and_can_exceed_one()
    {
        VortexIndicator vortex = new(1);
        vortex.Update(10m, 8m, 9m);
        Assert.False(vortex.IsInitialized);

        // Previous range 8..10 closed at 9; new bar 11..10.5 has VM+ = 3 while TR = 2 -> VI+ > 1.
        vortex.Update(11m, 10.5m, 11m);
        Assert.True(vortex.IsInitialized);
        Assert.Equal(3m / 2m, vortex.PlusVi);
        Assert.True(vortex.PlusVi > 1m);
    }

    [Fact]
    public void Reset_restores_the_initial_state_and_replays_identically()
    {
        VortexIndicator vortex = new(5);
        var bars = StressBars(80).Select(b => BarOf(b.H, b.L, b.C)).ToArray();
        List<(decimal, decimal, bool, bool)> first = [];
        foreach (Bar bar in bars)
        {
            vortex.Update(bar);
            first.Add((vortex.PlusVi, vortex.MinusVi, vortex.IsInitialized, vortex.HasInputs));
        }

        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
        Assert.Equal(0m, vortex.Value);
        Assert.Equal("VORTEX(5)", vortex.Name);

        List<(decimal, decimal, bool, bool)> second = [];
        foreach (Bar bar in bars)
        {
            vortex.Update(bar);
            second.Add((vortex.PlusVi, vortex.MinusVi, vortex.IsInitialized, vortex.HasInputs));
        }

        Assert.Equal(first, second);
    }

    [Fact]
    public void Single_value_quote_and_trade_inputs_are_refused_without_changing_state()
    {
        VortexIndicator vortex = new(2);
        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(100m)));
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Value);

        vortex.Update(BarOf(10m, 8m, 9m, 0));
        vortex.Update(BarOf(12m, 9m, 11m, 1));
        Assert.False(vortex.IsInitialized);
        vortex.Update(BarOf(13m, 10m, 12m, 2));
        Assert.True(vortex.IsInitialized);
        decimal plusBefore = vortex.PlusVi;
        decimal minusBefore = vortex.MinusVi;
        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(500m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(1m, 2m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(999m)));
        Assert.Equal(plusBefore, vortex.PlusVi);
        Assert.Equal(minusBefore, vortex.MinusVi);
        Assert.True(vortex.IsInitialized);
        Assert.Equal(plusBefore - minusBefore, vortex.Value);
    }

    [Fact]
    public void Factory_creation_parses_parameters_and_rejects_invalid_values()
    {
        CultureInfoScopeInvariant();
        BuiltinIndicatorFactory factory = new();
        IIndicator indicator = factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "21" });
        Assert.IsType<VortexIndicator>(indicator);
        Assert.Equal("VORTEX(21)", indicator.Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "0" }));
        Assert.NotNull(Record.Exception(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "abc" })));
    }

    private static void CultureInfoScopeInvariant()
    {
        Assert.Equal("iv", System.Globalization.CultureInfo.CurrentCulture.TwoLetterISOLanguageName);
    }
}