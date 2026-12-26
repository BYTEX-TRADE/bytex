using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex over N transitions between bars:
//   VI+ = sum |H - previous L| / sum TR,   VI- = sum |L - previous H| / sum TR,
//   TR = max(H - L, |H - previous C|, |L - previous C|).
// The first bar only provides the previous high, low and close, so N transitions need N + 1 bars.
public class VortexIndicatorTests
{
    [Fact]
    public void The_two_transition_example_gives_eight_sixths_and_three_sixths()
    {
        // H   L   C     |H - pL|   |L - pH|   TR
        // 10  8   9
        // 12  9   11    4          1          max(3, 3, 0) = 3
        // 13  10  12    4          2          max(3, 2, 1) = 3
        VortexIndicator vortex = new(2);
        Feed(vortex, (10m, 8m, 9m), (12m, 9m, 11m), (13m, 10m, 12m));

        Assert.True(vortex.IsInitialized);
        Assert.Equal(8m / 6m, vortex.Plus);
        Assert.Equal(3m / 6m, vortex.Minus);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_with_gaps_and_evictions()
    {
        // N = 2
        // H   L   C     |H - pL|  |L - pH|  TR                       window VI+      window VI-
        // 10  8   9
        // 12  9   11    4         1         3                        4/3             1/3       (one transition so far)
        // 20  18  19    11        6         max(2, 9, 7)    = 9      15/12           7/12      gap up
        // 19  17  18    1         3         max(2, 0, 2)    = 2      12/11           9/11
        // 11  9   10    6         10        max(2, 7, 9)    = 9      7/11            13/11     gap down
        // 12  10  11    3         1         max(2, 2, 0)    = 2      9/11            11/11
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(10m, 8m, 9m));
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));

        ((decimal High, decimal Low, decimal Close) Bar, decimal Plus, decimal Minus)[] rows =
        [
            ((12m, 9m, 11m), 4m / 3m, 1m / 3m),
            ((20m, 18m, 19m), 15m / 12m, 7m / 12m),
            ((19m, 17m, 18m), 12m / 11m, 9m / 11m),
            ((11m, 9m, 10m), 7m / 11m, 13m / 11m),
            ((12m, 10m, 11m), 9m / 11m, 1m),
        ];

        foreach (((decimal high, decimal low, decimal close), decimal plus, decimal minus) in rows)
        {
            vortex.Update(Make.Bar(high, low, close));
            Assert.Equal((plus, minus), (vortex.Plus, vortex.Minus));
        }
    }

    // Computed outside the engine with exact fractions (Python fractions.Fraction) and rounded once, to 28 decimals.
    private static readonly (decimal Plus, decimal Minus)[] ExactAtFourteen =
    [
        (1.0886987843313822602431337235m, 0.8090950022512381809995497524m),
        (1.0610307414104882459312839060m, 0.9430379746835443037974683544m),
        (1.0240279598077763215377894277m, 0.9423328964613368283093053735m),
        (1.0172935581495892779939472546m, 0.9723303069606571552096843926m),
        (0.9676996944565691837625491052m, 1.0419030990833697075512876473m),
        (0.9184043517679057116953762466m, 1.1201269265639165911151405258m),
        (0.7676724137931034482758620690m, 1.1831896551724137931034482759m),
        (0.7148163433759801898472967396m, 1.2426743706149401568303755675m),
        (0.6414877300613496932515337423m, 1.2875766871165644171779141104m),
        (0.6207710464201416207710464201m, 1.4051927616050354051927616050m),
        (0.5516853932584269662921348315m, 1.4003745318352059925093632959m),
        (0.5077533357374684457266498377m, 1.4551027767760548142805625676m),
        (0.5310899780541331382589612290m, 1.4831748354059985369422092173m),
        (0.5334565619223659889094269871m, 1.4772643253234750462107208872m),
        (0.6180039138943248532289628180m, 1.4407045009784735812133072407m),
        (0.6557377049180327868852459016m, 1.2750455373406193078324225865m),
        (0.7459295721317682695948504354m, 1.2934494509655433547898523287m),
        (0.7314418966187329965021375826m, 1.2949863972017100660707345511m),
        (0.7644351464435146443514644351m, 1.3121338912133891213389121339m),
        (0.7568389057750759878419452888m, 1.2809379070777247069040382110m),
        (0.8142027690933452434122376061m, 1.2143814202769093345243412238m),
        (0.9087470449172576832151300236m, 1.1498817966903073286052009456m),
        (1.0433212996389891696750902527m, 1.0474471376998452810727178958m),
        (1.0221193415637860082304526749m, 0.9753086419753086419753086420m),
        (1.1003218884120171673819742489m, 0.9425965665236051502145922747m),
        (1.1601804850535815002820078962m, 0.8911449520586576424139875917m),
    ];

    [Fact]
    public void Every_reading_of_the_bar_series_is_the_exact_fraction_to_the_last_digit()
    {
        VortexIndicator vortex = new();
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (i >= VortexIndicator.DefaultPeriod)
            {
                Assert.Equal(ExactAtFourteen[i - VortexIndicator.DefaultPeriod], (vortex.Plus, vortex.Minus));
            }
        }

        Assert.Equal(Series.Bars.Length - VortexIndicator.DefaultPeriod, ExactAtFourteen.Length);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(39)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        (decimal Plus, decimal Minus)?[] want = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(want[i].HasValue, vortex.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected.Plus, vortex.Plus, because: $"plus at index {i}");
                Check.Close(expected.Minus, vortex.Minus, because: $"minus at index {i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_bar_period_plus_one()
    {
        VortexIndicator vortex = new(3);
        Assert.False(vortex.HasInputs);

        for (int i = 1; i <= 3; i++)
        {
            vortex.Update(Make.Bar(11m, 9m, 10m));
            Assert.True(vortex.HasInputs);
            Assert.False(vortex.IsInitialized, $"after {i} bars");
        }

        vortex.Update(Make.Bar(11m, 9m, 10m));
        Assert.True(vortex.IsInitialized);
    }

    [Fact]
    public void Mirroring_prices_swaps_the_two_lines()
    {
        // Turning the chart upside down turns every reach up into the same reach down.
        VortexIndicator vortex = new(5);
        VortexIndicator mirrored = new(5);
        foreach (Ohlcv bar in Series.Bars)
        {
            vortex.Update(bar.High, bar.Low, bar.Close);
            mirrored.Update(200m - bar.Low, 200m - bar.High, 200m - bar.Close);
            Assert.Equal((vortex.Plus, vortex.Minus), (mirrored.Minus, mirrored.Plus));
        }
    }

    [Fact]
    public void Identical_bars_read_one_on_both_lines()
    {
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 10; i++)
        {
            vortex.Update(Make.Bar(101.5m, 100m, 100.75m));
        }

        Assert.Equal((1m, 1m), (vortex.Plus, vortex.Minus));
    }

    [Fact]
    public void A_window_without_any_true_range_reads_zero_and_recovers_on_the_next_range()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 5; i++)
        {
            vortex.Update(Make.Bar(50m, 50m, 50m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));

        // |52 - 50| = 2, |49 - 50| = 1, TR = 3
        vortex.Update(Make.Bar(52m, 49m, 51m));
        Assert.Equal((2m / 3m, 1m / 3m), (vortex.Plus, vortex.Minus));
    }

    [Fact]
    public void Movement_without_true_range_is_not_a_division_by_zero()
    {
        // The second bar stands still on the previous close, so TR is 0, yet it is 1 away from the previous high and low.
        VortexIndicator vortex = new(1);
        Feed(vortex, (10m, 8m, 9m), (9m, 9m, 9m));

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));
    }

    [Fact]
    public void An_extreme_bar_leaves_no_trace_once_it_has_left_the_window()
    {
        VortexIndicator disturbed = new(3);
        VortexIndicator clean = new(3);
        Feed(disturbed, (1_000_000_000_000_000_000_000_000_000m, 0.0001m, 5m), (9m, 3m, 7m));
        foreach (Ohlcv bar in Series.Bars.Take(5))
        {
            disturbed.Update(Make.Bar(bar));
            clean.Update(Make.Bar(bar));
        }

        Assert.Equal((clean.Plus, clean.Minus), (disturbed.Plus, disturbed.Minus));
    }

    [Fact]
    public void Single_prices_are_refused_and_change_nothing()
    {
        VortexIndicator vortex = new(1);
        Feed(vortex, (10m, 8m, 9m), (12m, 9m, 11m));

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(500m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(499m, 501m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(500m)));

        vortex.Update(Make.Bar(13m, 10m, 12m)); // |13 - 9| = 4, |10 - 12| = 2, TR = 3
        Assert.Equal((4m / 3m, 2m / 3m), (vortex.Plus, vortex.Minus));
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_the_window()
    {
        VortexIndicator vortex = new(1);
        Feed(vortex, (1001m, 999m, 1000m), (1002m, 1000m, 1001m));

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));

        vortex.Update(Make.Bar(10m, 8m, 9m));
        Assert.False(vortex.IsInitialized);
        vortex.Update(Make.Bar(12m, 9m, 11m));
        Assert.Equal((4m / 3m, 1m / 3m), (vortex.Plus, vortex.Minus));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected_by_name(int period) =>
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period)).ParamName);

    private static void Feed(VortexIndicator vortex, params (decimal High, decimal Low, decimal Close)[] bars)
    {
        foreach ((decimal high, decimal low, decimal close) in bars)
        {
            vortex.Update(high, low, close);
        }
    }
}
