using System.Globalization;
using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Botes & Siepman's Vortex Indicator (2010). Over a rolling window of N bar-to-bar transitions:
//   +VM = |high - prevLow|, -VM = |low - prevHigh|, TR = max(high - low, |high - prevClose|, |low - prevClose|)
//   PlusVi = sum(+VM) / sum(TR), MinusVi = sum(-VM) / sum(TR), Value = PlusVi - MinusVi.
// Because the first bar only seeds the previous high, low and close, outputs stay 0 during warm-up and
// IsInitialized becomes true after N transitions (bar N + 1).
public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_match_hand_derived_vortex_ratios_and_stay_zero_during_warmup()
    {
        // Bars (H, L, C): (10, 8, 9), (12, 9, 11), (13, 10, 12)
        // Transition 1: +VM = |12 - 8| = 4, -VM = |9 - 10| = 1, TR = max(3, 3, 0) = 3
        // Transition 2: +VM = |13 - 9| = 4, -VM = |10 - 12| = 2, TR = max(3, 2, 1) = 3
        // Sums over period 2: sum(+VM) = 8, sum(-VM) = 3, sum(TR) = 6 -> PlusVi = 8/6, MinusVi = 3/6.
        VortexIndicator vortex = new(2);
        Assert.Equal(2, vortex.Period);
        Assert.Equal("VORTEX(2)", vortex.Name);

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        // After 1 transition of 2, the rolling window is still warming up: outputs remain 0.
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.PlusVi);
        Check.Close(3m / 6m, vortex.MinusVi);
        Check.Close(5m / 6m, vortex.Value);
    }

    [Fact]
    public void Period_one_initializes_on_the_second_bar_and_tracks_each_single_transition()
    {
        // Period = 1 uses exactly 1 transition (initializes on bar 2).
        VortexIndicator vortex = new(1);

        vortex.Update(high: 10m, low: 8m, close: 9m);
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        // Transition 1: +VM = |12 - 8| = 4, -VM = |9 - 10| = 1, TR = max(3, |12 - 9| = 3, |9 - 9| = 0) = 3
        vortex.Update(high: 12m, low: 9m, close: 11m);
        Assert.True(vortex.IsInitialized);
        Check.Close(4m / 3m, vortex.PlusVi);
        Check.Close(1m / 3m, vortex.MinusVi);
        Check.Close(3m / 3m, vortex.Value);

        // Transition 2 (evicts transition 1): +VM = |13 - 9| = 4, -VM = |10 - 12| = 2, TR = 3
        vortex.Update(high: 13m, low: 10m, close: 12m);
        Check.Close(4m / 3m, vortex.PlusVi);
        Check.Close(2m / 3m, vortex.MinusVi);
        Check.Close(2m / 3m, vortex.Value);

        // Transition 3: flat bar sitting at previous close (12, 12, 12):
        // TR = max(0, |12 - 12|, |12 - 12|) = 0 while +VM = |12 - 10| = 2 and -VM = |12 - 13| = 1.
        // Zero TR guard must return (0, 0, 0) rather than dividing by zero.
        vortex.Update(high: 12m, low: 12m, close: 12m);
        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));
    }

    [Fact]
    public void A_rolling_window_drops_the_oldest_transition_when_a_new_bar_arrives()
    {
        // Continuing from the two-transition case above with a 4th bar (12, 7, 8):
        // Transition 3: +VM = |12 - 10| = 2, -VM = |7 - 13| = 6, TR = max(5, 0, 5) = 5.
        // Active transitions are 2 and 3: sum(+VM) = 4 + 2 = 6, sum(-VM) = 2 + 6 = 8, sum(TR) = 3 + 5 = 8.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        vortex.Update(Make.Bar(high: 12m, low: 7m, close: 8m));

        Assert.Equal(0.75m, vortex.PlusVi);
        Assert.Equal(1m, vortex.MinusVi);
        Assert.Equal(-0.25m, vortex.Value);
    }

    [Fact]
    public void True_range_includes_overnight_gaps_from_previous_close()
    {
        // Bar 0: (10, 8, 9)
        // Bar 1 (gap up): (20, 18, 19) -> H-L = 2, |20 - 9| = 11, |18 - 9| = 9 => TR = 11
        //   +VM = |20 - 8| = 12, -VM = |18 - 10| = 8
        // Bar 2 (gap down): (6, 4, 5) -> H-L = 2, |6 - 19| = 13, |4 - 19| = 15 => TR = 15
        //   +VM = |6 - 18| = 12, -VM = |4 - 20| = 16
        // Sums over period 2: sum(+VM) = 24, sum(-VM) = 24, sum(TR) = 26 -> PlusVi = 24/26, MinusVi = 24/26, Value = 0.
        VortexIndicator vortex = new(2);
        vortex.Update(high: 10m, low: 8m, close: 9m);
        vortex.Update(high: 20m, low: 18m, close: 19m);
        vortex.Update(high: 6m, low: 4m, close: 5m);

        Assert.True(vortex.IsInitialized);
        Check.Close(24m / 26m, vortex.PlusVi);
        Check.Close(24m / 26m, vortex.MinusVi);
        Assert.Equal(0m, vortex.Value);
    }

    [Fact]
    public void Steady_uptrend_and_downtrend_are_exact_mirror_images()
    {
        // Uptrend step +1 per bar with H - L = 1, C = midpoint:
        // +VM = |(10 + i) - (9 + i - 1)| = 2, -VM = |(9 + i) - (10 + i - 1)| = 0, TR = max(1, 1.5, 0.5) = 1.5
        // -> PlusVi = 2 / 1.5 = 4/3, MinusVi = 0.
        VortexIndicator up = new(4);
        VortexIndicator down = new(4);
        for (int i = 0; i < 10; i++)
        {
            up.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
            down.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99.5m - i));
        }

        Check.Close(4m / 3m, up.PlusVi);
        Assert.Equal(0m, up.MinusVi);
        Check.Close(4m / 3m, up.Value);

        Assert.Equal(up.PlusVi, down.MinusVi);
        Assert.Equal(up.MinusVi, down.PlusVi);
        Assert.Equal(-up.Value, down.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    public void Every_initialized_bar_matches_the_from_scratch_textbook_formula(int period)
    {
        (decimal?[] wantPlus, decimal?[] wantMinus) = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);
        int compared = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (wantPlus[i] is { } expectedPlus)
            {
                Assert.True(vortex.IsInitialized, $"expected initialized at index {i}");
                Check.Close(expectedPlus, vortex.PlusVi, because: $"PlusVi, index {i}");
                Check.Close(wantMinus[i]!.Value, vortex.MinusVi, because: $"MinusVi, index {i}");
                Check.Close(expectedPlus - wantMinus[i]!.Value, vortex.Value, because: $"Value, index {i}");
                compared++;
            }
            else
            {
                Assert.False(vortex.IsInitialized, $"unexpected initialized at index {i}");
                Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));
            }
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Fact]
    public void Zero_range_flat_windows_report_zero_and_recover_cleanly_when_range_returns()
    {
        VortexIndicator vortex = new(2);

        // Start with all-flat bars: zero TR across the full window.
        for (int i = 0; i < 4; i++)
        {
            vortex.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        // Active bar arrives: transition from (50,50,50) to (54,51,53):
        // +VM = |54 - 50| = 4, -VM = |51 - 50| = 1, TR = max(3, 4, 1) = 4.
        // Active window transitions: (0,0,0) and (4,1,4) -> PlusVi = 1, MinusVi = 0.25, Value = 0.75.
        vortex.Update(Make.Bar(high: 54m, low: 51m, close: 53m));
        Assert.Equal(1m, vortex.PlusVi);
        Assert.Equal(0.25m, vortex.MinusVi);
        Assert.Equal(0.75m, vortex.Value);

        // Flat bars return at 53:
        // Transition 1: (54,51,53) -> (53,53,53): +VM = 2, -VM = 1, TR = 0 (still paired with previous TR=4 -> sumTR=4).
        //   sum(+VM) = 4 + 2 = 6, sum(-VM) = 1 + 1 = 2, sum(TR) = 4 -> PlusVi = 1.5, MinusVi = 0.5, Value = 1.0.
        vortex.Update(Make.Bar(high: 53m, low: 53m, close: 53m));
        Assert.Equal(1.5m, vortex.PlusVi);
        Assert.Equal(0.5m, vortex.MinusVi);
        Assert.Equal(1m, vortex.Value);

        // Transition 2: (53,53,53) -> (53,53,53): active TR transitions are now (0, 0) -> sumTR = 0 -> outputs return to 0.
        vortex.Update(Make.Bar(high: 53m, low: 53m, close: 53m));
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        // Transition 3: (53,53,53) -> (55,52,54): +VM = 2, -VM = 1, TR = 3 -> PlusVi = 2/3, MinusVi = 1/3, Value = 1/3.
        vortex.Update(Make.Bar(high: 55m, low: 52m, close: 54m));
        Check.Close(2m / 3m, vortex.PlusVi);
        Check.Close(1m / 3m, vortex.MinusVi);
        Check.Close(1m / 3m, vortex.Value);
    }

    [Fact]
    public void High_precision_decimal_ratios_survive_large_bar_eviction_without_residual_drift()
    {
        // Exact decimal terminating ratios first:
        // (10,8,9), (12,9,11), (13,10,12), (15,11,14) over period 3:
        //   T1: +VM=4, -VM=1, TR=3
        //   T2: +VM=4, -VM=2, TR=3
        //   T3: +VM=5, -VM=2, TR=4
        //   Sums: +VM=13, -VM=5, TR=10 -> PlusVi = 1.3m, MinusVi = 0.5m, Value = 0.8m (exact decimal).
        VortexIndicator exact = new(3);
        exact.Update(10m, 8m, 9m);
        exact.Update(12m, 9m, 11m);
        exact.Update(13m, 10m, 12m);
        exact.Update(15m, 11m, 14m);
        Assert.Equal(1.3m, exact.PlusVi);
        Assert.Equal(0.5m, exact.MinusVi);
        Assert.Equal(0.8m, exact.Value);

        // Eviction scale stability: inject a huge 1e12 bar then sub-unit 1e-8 bars until the huge transition evicts.
        // RollingWindow uses WindowTotal so evicting the 1e12 term leaves exact sub-unit sums with zero drift.
        VortexIndicator scaled = new(2);
        scaled.Update(1_000_000_000_000m, 1_000_000_000_000m, 1_000_000_000_000m);
        scaled.Update(0.0000010m, 0.0000008m, 0.0000009m); // huge gap transition (will be evicted)
        scaled.Update(0.0000012m, 0.0000009m, 0.0000011m); // T_a: +VM=0.4e-6, -VM=0.1e-6, TR=0.3e-6
        scaled.Update(0.0000013m, 0.0000010m, 0.0000012m); // T_b: +VM=0.4e-6, -VM=0.2e-6, TR=0.3e-6

        // Active transitions are T_a and T_b: sum(+VM)=0.8e-6, sum(-VM)=0.3e-6, sum(TR)=0.6e-6 -> 8/6, 3/6, 5/6.
        Check.Close(8m / 6m, scaled.PlusVi, tolerance: 1e-20m);
        Check.Close(3m / 6m, scaled.MinusVi, tolerance: 1e-20m);
        Check.Close(5m / 6m, scaled.Value, tolerance: 1e-20m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected_with_period_param_name(int period)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
        Assert.Equal("period", ex.ParamName);
    }

    [Fact]
    public void Single_values_quotes_and_trades_are_refused_without_mutating_state()
    {
        VortexIndicator vortex = new();

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(price: 100m)));

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));
    }

    [Fact]
    public void Reset_clears_previous_bar_and_buffers_for_exact_bar_and_tuple_replay()
    {
        VortexIndicator vortex = new(4);
        List<(bool HasInputs, bool IsInitialized, decimal PlusVi, decimal MinusVi, decimal Value)> firstRun = [];

        foreach (Ohlcv bar in Series.Bars)
        {
            vortex.Update(Make.Bar(bar));
            firstRun.Add((vortex.HasInputs, vortex.IsInitialized, vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }

        // Inject an extreme bar before Reset() to verify no previous-bar state leaks across the reset.
        vortex.Update(high: 100_000m, low: 90_000m, close: 95_000m);
        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        // Replay via Update(Bar).
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(firstRun[i], (vortex.HasInputs, vortex.IsInitialized, vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }

        // Replay via Update(high, low, close).
        vortex.Reset();
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            Ohlcv bar = Series.Bars[i];
            vortex.Update(bar.High, bar.Low, bar.Close);
            Assert.Equal(firstRun[i], (vortex.HasInputs, vortex.IsInitialized, vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }
    }

    [Fact]
    public void Factory_registration_and_formatting_are_case_and_culture_invariant()
    {
        BuiltinIndicatorFactory factory = new();

        foreach (string key in new[] { "VORTEX", "vortex", "Vortex" })
        {
            IIndicator created = factory.Create(key, new Dictionary<string, string>());
            VortexIndicator typed = Assert.IsType<VortexIndicator>(created);
            Assert.Equal(VortexIndicator.DefaultPeriod, typed.Period);
            Assert.Equal("VORTEX(14)", typed.Name);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "0" }));
        Assert.Throws<ArgumentException>(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "7.5" }));
        Assert.Throws<ArgumentException>(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "7,5" }));
        Assert.Throws<ArgumentException>(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "abc" }));

        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;
            Assert.Equal("0,5", 0.5m.ToString(CultureInfo.CurrentCulture));

            VortexIndicator underCommaCulture = Assert.IsType<VortexIndicator>(
                factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "7" }));
            Assert.Equal("VORTEX(7)", underCommaCulture.Name);
            Assert.Equal(7, underCommaCulture.Period);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
