using System.Globalization;
using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Botes & Siepman's Vortex Indicator (2010):
// +VM = |high - previousLow|, -VM = |low - previousHigh|,
// TR  = max(high - low, |high - previousClose|, |low - previousClose|).
// Over N bar-to-bar transitions (N + 1 bars): +VI = sum(+VM) / sum(TR), -VI = sum(-VM) / sum(TR), Value = +VI - -VI.
public class VortexIndicatorTests
{
    [Fact]
    public void Worked_starter_vector_matches_hand_derived_ratios_and_rolling_eviction()
    {
        // (10,8,9), (12,9,11), (13,10,12) with period 2:
        //   Transition 1: +VM = |12 - 8| = 4, -VM = |9 - 10| = 1, TR = max(3, |12 - 9|, |9 - 9|) = 3
        //   Transition 2: +VM = |13 - 9| = 4, -VM = |10 - 12| = 2, TR = max(3, |13 - 11|, |10 - 11|) = 3
        //   Sum over 2 transitions: +VM = 8, -VM = 3, TR = 6 -> +VI = 8/6, -VI = 3/6, Value = 5/6.
        VortexIndicator vortex = new(2);

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.PlusVi);
        Check.Close(3m / 6m, vortex.MinusVi);
        Check.Close(5m / 6m, vortex.Value);

        // Transition 3 with (11,9,10): +VM = |11 - 10| = 1, -VM = |9 - 13| = 4, TR = max(2, |11 - 12|, |9 - 12|) = 3.
        // Transition 1 evicts, leaving +VM = 4 + 1 = 5, -VM = 2 + 4 = 6, TR = 3 + 3 = 6.
        vortex.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(vortex.IsInitialized);
        Check.Close(5m / 6m, vortex.PlusVi);
        Check.Close(1m, vortex.MinusVi);
        Check.Close(-1m / 6m, vortex.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_independent_naive_reference_across_periods(int period)
    {
        (decimal?[] expectedPlus, decimal?[] expectedMinus) = ReferenceVortex(Series.Bars, period);
        VortexIndicator vortex = new(period);
        int initializedCount = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expectedPlus[i].HasValue, vortex.IsInitialized);

            if (expectedPlus[i] is { } plus && expectedMinus[i] is { } minus)
            {
                Check.Close(plus, vortex.PlusVi, because: $"+VI period {period} index {i}");
                Check.Close(minus, vortex.MinusVi, because: $"-VI period {period} index {i}");
                Check.Close(plus - minus, vortex.Value, because: $"Value period {period} index {i}");
                initializedCount++;
            }
            else
            {
                Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));
            }
        }

        Assert.Equal(Series.Bars.Length - period, initializedCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Warmup_initializes_on_bar_period_plus_one(int period)
    {
        VortexIndicator vortex = new(period);

        for (int i = 0; i < period; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.True(vortex.HasInputs);
            Assert.False(vortex.IsInitialized, $"should not initialize after {i + 1} bars for period {period}");
            Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }

        vortex.Update(Make.Bar(Series.Bars[period]));
        Assert.True(vortex.IsInitialized);
    }

    [Fact]
    public void Zero_true_range_bars_report_zero_safely_without_dividing_by_zero()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 8; i++)
        {
            vortex.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        // Period 1 flat bar right after a wide bar has TR = 0 while +VM and -VM remain positive.
        VortexIndicator single = new(1);
        single.Update(Make.Bar(high: 105m, low: 95m, close: 100m));
        single.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        Assert.True(single.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (single.PlusVi, single.MinusVi, single.Value));

        // Returning to flat bars after active movement resets outputs to 0 once active TRs evict.
        VortexIndicator recovery = new(2);
        recovery.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        recovery.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        recovery.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        Assert.True(recovery.PlusVi > 0m);

        recovery.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        recovery.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        Assert.Equal((0m, 0m, 0m), (recovery.PlusVi, recovery.MinusVi, recovery.Value));
    }

    [Fact]
    public void Reset_clears_previous_bar_and_buffers_for_exact_replay()
    {
        VortexIndicator vortex = new(4);
        List<(bool HasInputs, bool IsInitialized, decimal PlusVi, decimal MinusVi, decimal Value)> firstRun = [];

        foreach (Ohlcv bar in Series.Bars)
        {
            vortex.Update(Make.Bar(bar));
            firstRun.Add((vortex.HasInputs, vortex.IsInitialized, vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }

        // Feed an extreme scale bar before resetting to ensure no previous-bar state survives Reset().
        vortex.Update(Make.Bar(high: 100_000m, low: 90_000m, close: 95_000m));
        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(firstRun[i], (vortex.HasInputs, vortex.IsInitialized, vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }

        vortex.Reset();
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            Ohlcv bar = Series.Bars[i];
            vortex.Update(bar.High, bar.Low, bar.Close);
            Assert.Equal(firstRun[i], (vortex.HasInputs, vortex.IsInitialized, vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }
    }

    [Fact]
    public void Single_values_quotes_and_trades_are_refused()
    {
        VortexIndicator vortex = new();

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(price: 100m)));
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
    }

    [Fact]
    public void Defaults_period_validation_and_eviction_precision_hold()
    {
        VortexIndicator defaults = new();
        Assert.Equal(14, VortexIndicator.DefaultPeriod);
        Assert.Equal(14, defaults.Period);
        Assert.Equal("VORTEX(14)", defaults.Name);

        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(-14));

        // Large outlier followed by small bars must recover exact small-scale ratios after eviction.
        VortexIndicator scaled = new(2);
        scaled.Update(Make.Bar(high: 1e27m, low: 0m, close: 0m));
        scaled.Update(Make.Bar(high: 1e27m, low: 0m, close: 0m));
        scaled.Update(Make.Bar(high: 1.2m, low: 1.0m, close: 1.1m));
        scaled.Update(Make.Bar(high: 1.4m, low: 1.1m, close: 1.3m));
        scaled.Update(Make.Bar(high: 1.5m, low: 1.2m, close: 1.4m));

        // Last two transitions:
        //   (1.2,1.0,1.1) -> (1.4,1.1,1.3): +VM = 0.4, -VM = 0.1, TR = 0.3
        //   (1.4,1.1,1.3) -> (1.5,1.2,1.4): +VM = 0.4, -VM = 0.2, TR = 0.3
        Check.Close(0.8m / 0.6m, scaled.PlusVi);
        Check.Close(0.3m / 0.6m, scaled.MinusVi);
        Check.Close(0.5m / 0.6m, scaled.Value);
    }

    [Fact]
    public void Behavior_and_factory_parsing_are_invariant_under_comma_decimal_culture()
    {
        VortexIndicator baseline = new(7);
        foreach (Ohlcv bar in Series.Bars)
        {
            baseline.Update(Make.Bar(bar));
        }

        using CommaDecimalCulture comma = new();

        BuiltinIndicatorFactory factory = new();
        IIndicator created = factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "7" });
        VortexIndicator underComma = Assert.IsType<VortexIndicator>(created);

        Assert.Equal("VORTEX(14)", new VortexIndicator().Name);
        Assert.Equal("VORTEX(7)", underComma.Name);
        Assert.Equal(7, underComma.Period);

        foreach (Ohlcv bar in Series.Bars)
        {
            underComma.Update(Make.Bar(bar));
        }

        Assert.Equal(baseline.PlusVi, underComma.PlusVi);
        Assert.Equal(baseline.MinusVi, underComma.MinusVi);
        Assert.Equal(baseline.Value, underComma.Value);

        Assert.Throws<ArgumentException>(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "7,5" }));
        Assert.Throws<ArgumentException>(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "7.5" }));
    }

    private static (decimal?[] PlusVi, decimal?[] MinusVi) ReferenceVortex(IReadOnlyList<Ohlcv> bars, int period)
    {
        decimal?[] plusVi = new decimal?[bars.Count];
        decimal?[] minusVi = new decimal?[bars.Count];

        for (int i = period; i < bars.Count; i++)
        {
            decimal plusVmSum = 0m;
            decimal minusVmSum = 0m;
            decimal trSum = 0m;

            for (int j = i - period + 1; j <= i; j++)
            {
                Ohlcv current = bars[j];
                Ohlcv previous = bars[j - 1];
                plusVmSum += Math.Abs(current.High - previous.Low);
                minusVmSum += Math.Abs(current.Low - previous.High);
                decimal tr = Math.Max(
                    current.High - current.Low,
                    Math.Max(Math.Abs(current.High - previous.Close), Math.Abs(current.Low - previous.Close)));
                trSum += tr;
            }

            plusVi[i] = trSum == 0m ? 0m : plusVmSum / trSum;
            minusVi[i] = trSum == 0m ? 0m : minusVmSum / trSum;
        }

        return (plusVi, minusVi);
    }

    private sealed class CommaDecimalCulture : IDisposable
    {
        private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;
        private readonly CultureInfo _previousUiCulture = CultureInfo.CurrentUICulture;

        public CommaDecimalCulture()
        {
            CultureInfo culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NumberDecimalSeparator = ",";
            culture.NumberFormat.NumberGroupSeparator = ".";
            culture.NumberFormat.CurrencyDecimalSeparator = ",";
            culture.NumberFormat.CurrencyGroupSeparator = ".";
            culture.NumberFormat.PercentDecimalSeparator = ",";
            culture.NumberFormat.NegativeSign = "~";
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            if (0.5m.ToString(CultureInfo.CurrentCulture) != "0,5")
            {
                Dispose();
                throw new InvalidOperationException("CommaDecimalCulture did not take.");
            }
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _previousCulture;
            CultureInfo.CurrentUICulture = _previousUiCulture;
        }
    }
}
