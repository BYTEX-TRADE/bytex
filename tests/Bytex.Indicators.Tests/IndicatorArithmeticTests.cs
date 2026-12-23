using System.Globalization;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class IndicatorArithmeticTests
{
    [Fact]
    public void Rsi_recovers_after_a_long_flat_loss_tail()
    {
        RelativeStrengthIndex rsi = new(3);
        rsi.UpdateRaw(60001m);
        for (int i = 0; i < 200; i++)
        {
            rsi.UpdateRaw(60000m);
        }

        rsi.UpdateRaw(60027m);
        Assert.True(rsi.IsInitialized);
        Assert.Equal(100m, rsi.Value);
        rsi.UpdateRaw(60009m);
        Assert.Equal(50m, rsi.Value);
    }

    [Fact]
    public void Identical_rounded_thirds_have_no_deviation()
    {
        foreach (decimal low in new[] { 1m, 100m })
        {
            CommodityChannelIndex cci = new();
            for (int i = 0; i < cci.Period; i++)
            {
                cci.Update(Make.Bar(low + 0.01m, low, low));
            }

            Assert.True(cci.IsInitialized);
            Assert.Equal(0m, cci.Value);
        }
    }

    [Fact]
    public void Bands_require_positive_width_and_invariant_names()
    {
        foreach (decimal k in new[] { -1m, 0m })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new BollingerBands(k: k));
            Assert.Throws<ArgumentOutOfRangeException>(() => new KeltnerChannel(k: k));
        }

        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;
            Assert.Equal("2,5", 2.5m.ToString(CultureInfo.CurrentCulture));
            Assert.Equal("BB(10,2.5)", new BollingerBands(10, 2.5m).Name);
            Assert.Equal("KC(20,1.5,10)", new KeltnerChannel(20, 1.5m).Name);
            Assert.Equal("SUPERTREND(10,2.5)", new Supertrend(10, 2.5m).Name);
            Assert.Equal("PSAR(0.02,0.2)", new ParabolicSar().Name);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Window_commits_only_a_representable_sum()
    {
        RollingWindow window = new(3);
        Assert.Equal(0m, window.Max());
        Assert.Equal(0m, window.Min());
        window.Add(5e28m);
        Assert.Throws<OverflowException>(() => window.Add(5e28m));
        Assert.Equal(1, window.Count);
        Assert.Equal(5e28m, window.Sum);
        window.Clear();
        Assert.Equal(0m, window.Max());
        Assert.Equal(0m, window.Min());
        window.Add(-5e28m);
        window.Add(5e28m);
        window.Add(5e28m);
        Assert.Throws<OverflowException>(() => window.Add(1m));
        Assert.Equal(-5e28m, window.Oldest);
        Assert.Equal(5e28m, window.Latest);
        window.Add(-5e28m);
        Assert.Equal(5e28m, window.Sum);
        Assert.Equal(-5e28m, window.Latest);
    }

    [Fact]
    public void Eviction_preserves_small_values_after_a_large_value_leaves()
    {
        foreach (decimal sign in new[] { 1m, -1m })
        {
            RollingWindow single = new(1);
            single.Add(sign * 1e28m);
            single.Add(sign * 0.1m);
            Assert.Equal(single.Oldest, single.Sum);

            RollingWindow pair = new(2);
            pair.Add(sign * 1e28m);
            pair.Add(sign * 0.1m);
            pair.Add(sign * 0.2m);
            Assert.Equal(sign * 0.3m, pair.Sum);
            pair.Clear();
            pair.Add(0.1m);
            Assert.Equal(0.1m, pair.Sum);
        }
    }

    [Fact]
    public void A_weighted_average_carries_low_digits_through_eviction_without_drift()
    {
        WeightedMovingAverage average = new(2);
        foreach (decimal sign in new[] { 1m, -1m })
        {
            average.UpdateRaw(sign * 1e28m);
            for (int i = 0; i < 10; i++)
            {
                average.UpdateRaw(sign * 0.1m);
                if (i > 0) { Assert.Equal(sign * 0.1m, average.Value); }
            }

            average.UpdateRaw(sign * 0.4m);
            Assert.Equal(sign * 0.3m, average.Value);
            average.Reset();
        }

        average.UpdateRaw(5e28m);
        Assert.Throws<OverflowException>(() => average.UpdateRaw(5e28m));
        Assert.Equal(5e28m, average.Value);
        Assert.Equal(1, average.Count);
        average.UpdateRaw(-5e28m);
        Assert.Equal(-5e28m / 3m, average.Value);
    }

    [Fact]
    public void Large_weighted_window_covers_warmup_eviction_and_reset()
    {
        WeightedMovingAverage average = new(46342);
        for (int i = 1; i <= 46343; i++)
        {
            average.UpdateRaw(i);
        }

        Assert.Equal((2m * 46342 + 1m) / 3m + 1m, average.Value);
        average.Reset();
        average.UpdateRaw(6m);
        Assert.Equal(6m, average.Value);
    }

    [Fact]
    public void Largest_ema_period_keeps_a_positive_alpha()
    {
        ExponentialMovingAverage average = new(int.MaxValue);
        Assert.Equal(2m / 2147483648m, average.Alpha);
        average.UpdateRaw(0m);
        average.UpdateRaw(1m);
        Assert.True(average.Value > 0m);
    }

    [Fact]
    public void Atr_smooths_large_representable_ranges()
    {
        AverageTrueRange atr = new(100);
        for (int i = 0; i < 100; i++)
        {
            atr.Update(1e27m, 0m, 0m);
        }

        atr.Update(2e27m, 0m, 0m);
        Assert.Equal(1.01e27m, atr.Value);
    }

    [Fact]
    public void Large_directional_ratios_stay_bounded()
    {
        ChandeMomentumOscillator momentum = new(2);
        momentum.UpdateRaw(0m);
        momentum.UpdateRaw(1e27m);
        momentum.UpdateRaw(3e27m);
        Assert.Equal(100m, momentum.Value);
        momentum.Reset();
        momentum.UpdateRaw(0m);
        momentum.UpdateRaw(6e28m);
        momentum.UpdateRaw(4e28m);
        Assert.Equal(50m, momentum.Value);
        MoneyFlowIndex mfi = new(2);
        mfi.Update(Make.Bar(1e14m, 1e14m, 1e14m, 1e13m));
        mfi.Update(Make.Bar(2e14m, 2e14m, 2e14m, 1e13m));
        mfi.Update(Make.Bar(3e14m, 3e14m, 3e14m, 2e14m));
        Assert.Equal(100m, mfi.Value);
        mfi.Update(Make.Bar(2e14m, 2e14m, 2e14m, 1e14m));
        Assert.Equal(75m, mfi.Value);
    }

    [Fact]
    public void Book_measurement_is_atomic_even_at_the_decimal_boundary()
    {
        BookImbalance book = new(2);
        book.Update(Make.Quote(1m, 2m, 6e28m, 2e28m));
        Assert.Equal(0.5m, book.Value);
        book.Update(Make.Book([(1m, 2e28m)], [(2m, 6e28m)]));
        Assert.Equal(-0.5m, book.Value);
        Assert.Throws<OverflowException>(() => book.Update(Make.Book([(1m, 9m)], [(2m, 5e28m), (3m, 5e28m)])));
        Assert.Equal(2e28m, book.BidSize);
        Assert.Equal(6e28m, book.AskSize);
        Assert.Equal(-0.5m, book.Value);
    }

    [Fact]
    public void Double_ema_handles_large_inputs_of_both_signs()
    {
        foreach (decimal sign in new[] { -1m, 1m })
        {
            DoubleExponentialMovingAverage dema = new(3);
            dema.UpdateRaw(sign * 4e28m);
            Assert.Equal(sign * 4e28m, dema.Value);
            dema.UpdateRaw(sign * 6e28m);
            Assert.Equal(sign * 5.5e28m, dema.Value);
            dema.UpdateRaw(sign * 4e28m);
            Assert.Equal(sign * 4.5e28m, dema.Value);
        }
    }

    [Fact]
    public void Midpoints_and_typical_prices_do_not_overflow_on_large_equal_values()
    {
        // 7e28 + 7e28 overflows a decimal, but the midpoint and the typical price of
        // equal 7e28 values are 7e28 itself, so none of these may throw.
        const decimal large = 7e28m;

        DonchianChannel donchian = new(1);
        donchian.Update(Make.Bar(large, large, large));
        Assert.Equal(large, donchian.Middle);

        DonchianChannel excluded = new(1, excludeCurrent: true);
        excluded.Update(Make.Bar(large, large, large));
        excluded.Update(Make.Bar(large, large, large));
        Assert.Equal(large, excluded.Middle);

        DonchianChannel negative = new(1);
        negative.Update(Make.Bar(-large, -large, -large));
        Assert.Equal(-large, negative.Middle);

        Ichimoku ichimoku = new(1, 1, 1);
        ichimoku.Update(Make.Bar(large, large, large));
        Assert.Equal(large, ichimoku.ConversionLine);
        Assert.Equal(large, ichimoku.BaseLine);
        Assert.Equal(large, ichimoku.SpanAAhead);
        Assert.Equal(large, ichimoku.SpanBAhead);

        Supertrend supertrend = new(1);
        supertrend.Update(Make.Bar(large, large, large));
        Assert.Equal(large, supertrend.Value);

        CommodityChannelIndex cci = new(1);
        cci.Update(Make.Bar(large, large, large));
        Assert.Equal(0m, cci.Value);

        MoneyFlowIndex mfi = new(1);
        mfi.Update(Make.Bar(large, large, large));
        mfi.Update(Make.Bar(large, large, large));
        Assert.Equal(50m, mfi.Value);

        BollingerBands bands = new(1);
        bands.Update(Make.Bar(large, large, large));
        Assert.Equal(large, bands.Middle);
        Assert.Equal(large, bands.Upper);
        Assert.Equal(large, bands.Lower);

        KeltnerChannel keltner = new(1, atrPeriod: 1);
        keltner.Update(Make.Bar(large, large, large));
        Assert.Equal(large, keltner.Middle);

        VolumeWeightedAveragePrice vwap = new();
        vwap.Update(Make.Bar(large, large, large));
        Assert.Equal(large, vwap.Value);
    }
}
