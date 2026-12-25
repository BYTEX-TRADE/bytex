using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Why: the Vortex lines are ratios of directional movement to true range over a sliding window,
// so a wrong warm-up, a stale evicted sample, or a true range that ignores the previous close
// all show up as plausible-looking numbers. Every expectation below is computed directly from
// the definition in the test, independently of the indicator's rolling windows.
public class VortexIndicatorTests
{
    // Period 2 over two transitions:
    // bars (10,8,9), (12,9,11), (13,10,12).
    // TR: 2 (first bar high-low), then max(3, |12-9|=3, |9-9|=0) = 3, then max(3, |13-11|=2, |10-11|=1) = 3.
    // Summed true range = 6.
    // +VM: |12-8| + |13-9| = 4 + 4 = 8 -> ViPlus = 8/6 = 4/3.
    // -VM: |9-10| + |10-12| = 1 + 2 = 3 -> ViMinus = 3/6 = 1/2.
    [Fact]
    public void The_two_lines_are_directional_movement_over_true_range()
    {
        VortexIndicator vortex = new(2);

        vortex.Update(Make.Bar(10m, 8m, 9m));
        vortex.Update(Make.Bar(12m, 9m, 11m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);

        vortex.Update(Make.Bar(13m, 10m, 12m));

        Assert.True(vortex.IsInitialized);
        Check.Close(4m / 3m, vortex.ViPlus);
        Check.Close(1m / 2m, vortex.ViMinus);
    }

    // Adding (15,9,11) evicts the first transition.
    // New TR: max(6, |15-12|=3, |9-12|=3) = 6; +VM = |15-10| = 5; -VM = |9-13| = 4.
    // Window is now transitions 2 and 3: TR = 3 + 6 = 9, +VM = 4 + 5 = 9 -> 1,
    // -VM = 2 + 4 = 6 -> 2/3.
    [Fact]
    public void The_window_slides_and_drops_the_oldest_transition()
    {
        VortexIndicator vortex = new(2);

        vortex.Update(Make.Bar(10m, 8m, 9m));
        vortex.Update(Make.Bar(12m, 9m, 11m));
        vortex.Update(Make.Bar(13m, 10m, 12m));
        vortex.Update(Make.Bar(15m, 9m, 11m));

        Check.Close(1m, vortex.ViPlus);
        Check.Close(2m / 3m, vortex.ViMinus);
    }

    // A gap up leaves the current bar's own range behind:
    // bars (10,9,10), (12,11,12). TR = max(1, |12-10|=2, |11-10|=1) = 2.
    // +VM = |12-9| = 3 -> 3/2; -VM = |11-10| = 1 -> 1/2.
    [Fact]
    public void True_range_includes_the_previous_close_across_a_gap()
    {
        VortexIndicator vortex = new(1);

        vortex.Update(Make.Bar(10m, 9m, 10m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(12m, 11m, 12m));

        Assert.True(vortex.IsInitialized);
        Check.Close(3m / 2m, vortex.ViPlus);
        Check.Close(1m / 2m, vortex.ViMinus);
    }

    // Three flat bars have no true range. The window is full, the indicator is initialized,
    // and both lines read zero rather than dividing by zero.
    [Fact]
    public void A_flat_window_reads_zero_instead_of_dividing_by_zero()
    {
        VortexIndicator vortex = new(2);

        vortex.Update(Make.Bar(5m, 5m, 5m));
        vortex.Update(Make.Bar(5m, 5m, 5m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(5m, 5m, 5m));

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_refused(int period)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));

        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void The_factory_builds_the_indicator_with_the_period_it_was_given()
    {
        BuiltinIndicatorFactory factory = new();

        VortexIndicator indicator = Assert.IsType<VortexIndicator>(factory.Create("vortex", new Dictionary<string, string> { ["period"] = "9" }));

        Assert.Equal(9, indicator.Period);
        Assert.Equal("VORTEX(9)", indicator.Name);
    }

    [Fact]
    public void Reset_returns_the_indicator_to_a_new_state_and_a_replay_is_identical()
    {
        Bars series = new(
        [
            (10m, 8m, 9m), (12m, 9m, 11m), (13m, 10m, 12m), (15m, 9m, 11m),
            (14m, 11m, 13m), (16m, 12m, 15m), (15m, 13m, 14m), (17m, 14m, 16m),
        ]);
        VortexIndicator vortex = new(3);

        List<(bool, decimal, decimal)> first = Run(vortex, series);
        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);

        List<(bool, decimal, decimal)> second = Run(vortex, series);

        Assert.Equal(first, second);
        Assert.True(second[^1].Item1);
    }

    [Fact]
    public void Every_value_matches_a_from_scratch_reference_calculation()
    {
        const int period = 4;
        Bars series = new(
        [
            (100.0m, 98.5m, 99.25m), (101.2m, 99.1m, 100.8m), (100.4m, 97.9m, 98.2m),
            (102.6m, 100.0m, 101.9m), (104.1m, 101.3m, 103.7m), (103.0m, 100.8m, 101.1m),
            (101.7m, 99.4m, 100.2m), (99.8m, 96.7m, 97.3m), (98.9m, 97.1m, 98.6m),
            (100.5m, 98.0m, 100.1m), (103.3m, 100.2m, 102.9m), (106.0m, 102.7m, 105.4m),
            (107.2m, 104.5m, 104.9m), (105.8m, 103.2m, 103.6m), (104.0m, 101.9m, 103.1m),
            (105.5m, 102.4m, 105.0m), (108.2m, 105.1m, 107.6m), (109.4m, 106.7m, 107.0m),
            (107.9m, 105.5m, 106.2m), (106.4m, 103.8m, 104.1m), (105.0m, 103.4m, 104.8m),
            (107.7m, 104.6m, 107.2m), (110.1m, 107.0m, 109.5m), (111.3m, 108.4m, 108.9m),
        ]);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < series.Count; i++)
        {
            vortex.Update(Make.Bar(series.High[i], series.Low[i], series.Close[i]));

            Assert.Equal(i + 1 >= period + 1, vortex.IsInitialized);
            if (!vortex.IsInitialized)
            {
                continue;
            }

            (decimal plus, decimal minus) = Reference(series, i, period);
            Check.Close(plus, vortex.ViPlus, because: $"ViPlus on bar {i + 1}");
            Check.Close(minus, vortex.ViMinus, because: $"ViMinus on bar {i + 1}");
        }
    }

    private static List<(bool, decimal, decimal)> Run(VortexIndicator vortex, Bars series)
    {
        List<(bool, decimal, decimal)> states = [];
        for (int i = 0; i < series.Count; i++)
        {
            vortex.Update(Make.Bar(series.High[i], series.Low[i], series.Close[i]));
            states.Add((vortex.IsInitialized, vortex.ViPlus, vortex.ViMinus));
        }

        return states;
    }

    /// <summary>The definition evaluated from the raw bars at <paramref name="index"/>, with no rolling state.</summary>
    private static (decimal Plus, decimal Minus) Reference(Bars bars, int index, int period)
    {
        decimal sumTrueRange = 0m;
        decimal sumPositive = 0m;
        decimal sumNegative = 0m;
        for (int i = index - period + 1; i <= index; i++)
        {
            decimal high = bars.High[i];
            decimal low = bars.Low[i];
            decimal previousHigh = bars.High[i - 1];
            decimal previousLow = bars.Low[i - 1];
            decimal previousClose = bars.Close[i - 1];
            sumTrueRange += Math.Max(high - low, Math.Max(Math.Abs(high - previousClose), Math.Abs(low - previousClose)));
            sumPositive += Math.Abs(high - previousLow);
            sumNegative += Math.Abs(low - previousHigh);
        }

        return sumTrueRange == 0m ? (0m, 0m) : (sumPositive / sumTrueRange, sumNegative / sumTrueRange);
    }

    private sealed class Bars((decimal High, decimal Low, decimal Close)[] rows)
    {
        public decimal[] High { get; } = rows.Select(r => r.High).ToArray();

        public decimal[] Low { get; } = rows.Select(r => r.Low).ToArray();

        public decimal[] Close { get; } = rows.Select(r => r.Close).ToArray();

        public int Count => High.Length;
    }
}
