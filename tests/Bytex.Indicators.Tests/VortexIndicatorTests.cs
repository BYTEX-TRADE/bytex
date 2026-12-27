using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Expected values below are derived independently from Botes & Siepman (2010), "The Vortex Indicator",
// Technical Analysis of Stocks & Commodities (Jan 2010), verified with 50-digit Python Decimal arithmetic:
//   VM+_t = |High_t - Low_{t-1}|
//   VM-_t = |Low_t  - High_{t-1}|
//   TR_t  = max(High_t - Low_t, |High_t - Close_{t-1}|, |Low_t - Close_{t-1}|)
//   VI+   = sum(VM+, N) / sum(TR, N)
//   VI-   = sum(VM-, N) / sum(TR, N)
//   Value = VI+ - VI-
public class VortexIndicatorTests
{
    private static readonly (decimal High, decimal Low, decimal Close)[] MultiRegimeBars =
    [
        (100.00m, 98.00m, 99.50m),   // bar 0 (seed)
        (102.50m, 99.00m, 102.00m),  // bar 1 (uptrend)
        (105.00m, 101.25m, 104.50m), // bar 2 (uptrend)
        (108.00m, 106.00m, 107.25m), // bar 3 (gap up)
        (107.50m, 106.50m, 107.00m), // bar 4 (inside bar)
        (106.00m, 103.00m, 103.50m), // bar 5 (reversal down)
        (101.00m, 97.50m, 98.00m),   // bar 6 (gap down)
        (99.00m, 96.00m, 96.50m),    // bar 7 (downtrend)
        (97.00m, 95.00m, 96.75m),    // bar 8 (continuation)
        (100.00m, 96.50m, 99.75m),   // bar 9 (rebound)
    ];

    [Fact]
    public void Two_transition_hand_calculated_example_matches_exact_ratios()
    {
        // Transitions:
        //   (10,8,9) -> (12,9,11): VM+ = |12-8| = 4, VM- = |9-10| = 1, TR = max(3, 3, 0) = 3
        //   (12,9,11) -> (13,10,12): VM+ = |13-9| = 4, VM- = |10-12| = 2, TR = max(3, 2, 1) = 3
        // Summed over period 2: TR = 6, VI+ = 8/6, VI- = 3/6, Value = 5/6.
        VortexIndicator vortex = new(2);
        vortex.Update(10m, 8m, 9m);
        Assert.False(vortex.IsInitialized);
        vortex.Update(12m, 9m, 11m);
        Assert.False(vortex.IsInitialized);
        vortex.Update(13m, 10m, 12m);

        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.ViPlus, 1e-18m);
        Check.Close(3m / 6m, vortex.ViMinus, 1e-18m);
        Check.Close(5m / 6m, vortex.Value, 1e-18m);
    }

    [Fact]
    public void Period_three_matches_independent_reference_bar_by_bar()
    {
        (int Bar, decimal ViPlus, decimal ViMinus, decimal Value)[] expected =
        [
            (3, 1.604651162790697674418605m, 0.302325581395348837209302m, 1.302325581395348837209302m),
            (4, 1.727272727272727272727273m, 0.454545454545454545454545m, 1.272727272727272727272727m),
            (5, 1.029411764705882352941176m, 0.823529411764705882352941m, 0.205882352941176470588235m),
            (6, 0.363636363636363636363636m, 1.318181818181818181818182m, -0.954545454545454545454545m),
            (7, 0.307692307692307692307692m, 1.384615384615384615384615m, -1.076923076923076923076923m),
            (8, 0.409090909090909090909091m, 1.590909090909090909090909m, -1.181818181818181818181818m),
            (9, 0.882352941176470588235294m, 1.117647058823529411764706m, -0.235294117647058823529412m),
        ];

        VortexIndicator vortex = new(3);
        int cursor = 0;

        for (int i = 0; i < MultiRegimeBars.Length; i++)
        {
            (decimal h, decimal l, decimal c) = MultiRegimeBars[i];
            vortex.Update(h, l, c);

            if (i < 3)
            {
                Assert.False(vortex.IsInitialized, $"should not initialize before bar 3 (bar {i})");
                Assert.Equal(0m, vortex.ViPlus);
                Assert.Equal(0m, vortex.ViMinus);
                Assert.Equal(0m, vortex.Value);
            }
            else
            {
                Assert.True(vortex.IsInitialized);
                (int barIndex, decimal expPlus, decimal expMinus, decimal expVal) = expected[cursor++];
                Assert.Equal(barIndex, i);
                Check.Close(expPlus, vortex.ViPlus, because: $"bar {i} VI+");
                Check.Close(expMinus, vortex.ViMinus, because: $"bar {i} VI-");
                Check.Close(expVal, vortex.Value, because: $"bar {i} Value");
                Assert.Equal(vortex.ViPlus - vortex.ViMinus, vortex.Value);
            }
        }

        Assert.Equal(expected.Length, cursor);
    }

    [Fact]
    public void Period_five_matches_independent_reference_including_exact_tie_bar()
    {
        (int Bar, decimal ViPlus, decimal ViMinus, decimal Value)[] expected =
        [
            (5, 1.222222222222222222222222m, 0.587301587301587301587302m, 0.634920634920634920634921m),
            (6, 0.917808219178082191780822m, 0.917808219178082191780822m, 0.000000000000000000000000m),
            (7, 0.700000000000000000000000m, 1.171428571428571428571429m, -0.471428571428571428571429m),
            (8, 0.406250000000000000000000m, 1.468750000000000000000000m, -1.062500000000000000000000m),
            (9, 0.540540540540540540540541m, 1.216216216216216216216216m, -0.675675675675675675675676m),
        ];

        VortexIndicator vortex = new(5);
        int cursor = 0;

        for (int i = 0; i < MultiRegimeBars.Length; i++)
        {
            (decimal h, decimal l, decimal c) = MultiRegimeBars[i];
            vortex.Update(Make.Bar(h, l, c));

            if (i < 5)
            {
                Assert.False(vortex.IsInitialized);
            }
            else
            {
                Assert.True(vortex.IsInitialized);
                (int barIndex, decimal expPlus, decimal expMinus, decimal expVal) = expected[cursor++];
                Assert.Equal(barIndex, i);
                Check.Close(expPlus, vortex.ViPlus, because: $"bar {i} VI+");
                Check.Close(expMinus, vortex.ViMinus, because: $"bar {i} VI-");
                Check.Close(expVal, vortex.Value, because: $"bar {i} Value");
            }
        }

        Assert.Equal(expected.Length, cursor);
    }

    [Fact]
    public void Period_one_initializes_on_the_second_bar()
    {
        VortexIndicator vortex = new(1);

        vortex.Update(100m, 90m, 95m);
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        // VM+ = |110 - 90| = 20, VM- = |100 - 100| = 0, TR = max(10, |110-95|=15, |100-95|=5) = 15
        vortex.Update(110m, 100m, 105m);
        Assert.True(vortex.IsInitialized);
        Check.Close(20m / 15m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
        Check.Close(20m / 15m, vortex.Value);
    }

    [Fact]
    public void Flat_bars_with_zero_true_range_report_zero_and_recover_when_movement_resumes()
    {
        VortexIndicator vortex = new(3);

        for (int i = 0; i < 5; i++)
        {
            vortex.Update(100m, 100m, 100m);
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
        Assert.Equal(0m, vortex.Value);

        // One upward bar enters the 3-bar window: VM+ = 5, VM- = 1, TR = 5 (other two bars in window are 0)
        vortex.Update(105m, 101m, 104m);
        Assert.Equal(1m, vortex.ViPlus);
        Assert.Equal(0.2m, vortex.ViMinus);
        Assert.Equal(0.8m, vortex.Value);
    }

    [Fact]
    public void Vortex_is_scale_invariant_across_satoshi_and_large_prices()
    {
        VortexIndicator baseline = new(4);
        VortexIndicator satoshi = new(4);
        VortexIndicator large = new(4);

        const decimal tinyScale = 0.00000001m;
        const decimal bigScale = 1_000_000m;

        foreach ((decimal h, decimal l, decimal c) in MultiRegimeBars)
        {
            baseline.Update(h, l, c);
            satoshi.Update(h * tinyScale, l * tinyScale, c * tinyScale);
            large.Update(h * bigScale, l * bigScale, c * bigScale);

            if (baseline.IsInitialized)
            {
                Check.Close(baseline.ViPlus, satoshi.ViPlus);
                Check.Close(baseline.ViMinus, satoshi.ViMinus);
                Check.Close(baseline.Value, satoshi.Value);
                Check.Close(baseline.ViPlus, large.ViPlus);
                Check.Close(baseline.ViMinus, large.ViMinus);
                Check.Close(baseline.Value, large.Value);
            }
        }
    }

    [Fact]
    public void Single_value_quote_and_trade_inputs_are_refused()
    {
        VortexIndicator vortex = new(14);

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(100m)));
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
    }

    [Fact]
    public void Non_negative_lines_and_value_identity_hold_across_shared_series()
    {
        VortexIndicator vortex = new(7);

        foreach (Ohlcv bar in Series.Bars)
        {
            vortex.Update(Make.Bar(bar));
            if (vortex.IsInitialized)
            {
                Assert.True(vortex.ViPlus >= 0m);
                Assert.True(vortex.ViMinus >= 0m);
                Assert.Equal(vortex.ViPlus - vortex.ViMinus, vortex.Value);
            }
        }

        Assert.True(vortex.IsInitialized);
    }

    [Fact]
    public void Bar_overload_matches_high_low_close_overload_identically()
    {
        VortexIndicator byBar = new(4);
        VortexIndicator byValues = new(4);

        foreach ((decimal h, decimal l, decimal c) in MultiRegimeBars)
        {
            byBar.Update(Make.Bar(h, l, c));
            byValues.Update(h, l, c);

            Assert.Equal(byValues.IsInitialized, byBar.IsInitialized);
            Assert.Equal(byValues.ViPlus, byBar.ViPlus);
            Assert.Equal(byValues.ViMinus, byBar.ViMinus);
            Assert.Equal(byValues.Value, byBar.Value);
        }
    }
}
