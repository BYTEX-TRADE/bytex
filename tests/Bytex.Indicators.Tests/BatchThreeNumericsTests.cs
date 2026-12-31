using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public sealed class BatchThreeNumericsTests
{
    // One instance receives the rejected input. The other sees accepted observations only.
    private static void Compare<T>(Func<T> create, Action<T> seed, Action<T> assertRejected,
        Func<T, object> read, params Action<T>[] continuation) where T : Indicator
    {
        T control = create(), subject = create();
        seed(control);
        seed(subject);
        assertRejected(subject);
        Same();
        foreach (var next in continuation)
        {
            next(control);
            next(subject);
            Same();
        }

        void Same() => Assert.Equal((control.HasInputs, control.IsInitialized, read(control)),
            (subject.HasInputs, subject.IsInitialized, read(subject)));
    }

    private static void Prices(Indicator indicator, params decimal[] observations)
    {
        foreach (decimal value in observations) { indicator.UpdateRaw(value); }
    }

    [Fact]
    public void RejectedRegressionSlopeDoesNotChangeNextWindow()
    {
        // A two-point slope of 1e29 cannot be represented. The next valid slope must still be positive.
        Compare(() => new LinearRegression(2), a => Prices(a, 0m, -5e28m),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(5e28m)),
            a => (a.Slope, a.Intercept, a.Value, a.RSquared),
            a => a.UpdateRaw(0m), a => a.UpdateRaw(1m));
    }

    [Fact]
    public void Issue3553_Flat_and_rising_histories_are_distinct()
    {
        RelativeStrengthIndex flat = new(3), rising = new(3);
        for (int i = 0; i < 10; i++)
        {
            flat.UpdateRaw(27m);
            rising.UpdateRaw(27m + i);
            Assert.Equal(i >= 3, flat.IsInitialized);
            if (i >= 3)
            {
                Assert.Equal(50m, flat.Value);
                Assert.Equal(100m, rising.Value);
            }
        }
    }

    [Theory]
    [InlineData("Donchian")]
    [InlineData("Bollinger")]
    [InlineData("Keltner")]
    [InlineData("VWAP")]
    [InlineData("MFI")]
    [InlineData("CCI")]
    [InlineData("Ichimoku")]
    public void Issue3635_Equal_extreme_prices_are_their_own_mean(string kind)
    {
        const decimal price = decimal.MaxValue;
        var bar = Make.Bar(price, price, price);
        Indicator input = kind switch
        {
            "Donchian" => new DonchianChannel(1),
            "Bollinger" => new BollingerBands(1),
            "Keltner" => new KeltnerChannel(1, atrPeriod: 1),
            "VWAP" => new VolumeWeightedAveragePrice(),
            "MFI" => new MoneyFlowIndex(1),
            "CCI" => new CommodityChannelIndex(1),
            _ => new Ichimoku(1, 1, 1, 1),
        };
        input.Update(bar);
        if (input is MoneyFlowIndex or Ichimoku) { input.Update(bar); }
        Assert.True(input.IsInitialized);
        switch (input)
        {
            case DonchianChannel dc: Assert.Equal(price, dc.Middle); break;
            case BollingerBands bb: Assert.Equal(price, bb.Middle); break;
            case KeltnerChannel kc: Assert.Equal(price, kc.Middle); break;
            case VolumeWeightedAveragePrice avg: Assert.Equal(price, avg.Value); break;
            case MoneyFlowIndex mfi: Assert.Equal(50m, mfi.Value); break;
            case CommodityChannelIndex cci: Assert.Equal(0m, cci.Value); break;
            case Ichimoku cloud: Assert.Equal(price, cloud.SpanAAhead); break;
        }
    }

    [Fact]
    public void Issue4014_Wilder_range_accumulates_sub_quantum_changes()
    {
        const decimal tick = 1e-28m;
        AverageTrueRange atr = new(7);
        atr.Update(0, 0, 0);
        for (int i = 0; i < 40; i++) { atr.Update(tick, 0, 0); }
        Assert.True(atr.IsInitialized);
        Assert.Equal(tick, atr.Value);
        atr.Reset();
        atr.UpdateRaw(0);
        Assert.Equal(0m, atr.Value);
    }

    [Fact]
    public void Issue4019_Deviation_and_offset_accumulation_allow_large_inputs()
    {
        CommodityChannelIndex cci = new(3);
        Prices(cci, 0, 0, 6e28m);
        // Mean = 2e28. The average absolute distance is 8e28 / 3.
        Assert.Equal(100m, cci.Value, 20);
        cci.UpdateRaw(0);
        Assert.Equal(-50m, cci.Value, 20);
    }

    [Fact]
    public void Issue4019_Only_the_average_needs_to_fit_the_price_window()
    {
        CommodityChannelIndex cci = new(3);
        Prices(cci, 2e28m, 2e28m, 6.5e28m);
        // Sum = 10.5e28 but the mean is 3.5e28 and mean absolute deviation is 2e28.
        Assert.Equal(100m, cci.Value);
        cci.UpdateRaw(2e28m);
        Assert.Equal(-50m, cci.Value);
        cci.UpdateRaw(2e28m);
        cci.UpdateRaw(2e28m);
        Assert.Equal(0m, cci.Value);
    }


    [Fact]
    public void Issue4412_Window_consumers_round_the_final_mean_only()
    {
        const decimal large = 60000000000000000000000000001m;
        const decimal expected = 30000000000000000000000000001m;
        RollingWindow window = new(2);
        SimpleMovingAverage sma = new(2);
        BollingerBands bands = new(2, 0.1m);
        foreach (var value in new[] { large, 0.4m })
        {
            window.Add(value);
            sma.UpdateRaw(value);
            bands.UpdateRaw(value);
        }
        Assert.Equal((expected, expected, expected), (window.Average, sma.Value, bands.Middle));
    }

    [Fact]
    public void Issue4491_Aroon_keeps_extrema_at_the_same_age()
    {
        Compare(() => new AroonOscillator(2), a => a.Update(10, -5e28m),
            a => Assert.Throws<OverflowException>(() => a.Update(90, -4e28m)),
            a => (a.AroonUp, a.AroonDown), a => a.Update(11, 0), a => a.Update(9, 2));
    }

    [Fact]
    public void Issue4493_Money_flow_windows_advance_together()
    {
        Compare(() => new MoneyFlowIndex(3),
            a => { a.Update(Make.Bar(1, 1, 1)); a.Update(Make.Bar(4, 4, 4, 0.25e28m)); a.Update(Make.Bar(3, 3, 3, 2e28m)); },
            a => Assert.Throws<OverflowException>(() => a.Update(Make.Bar(2, 2, 2, 2e28m))), a => a.Value,
            a => a.Update(Make.Bar(4, 4, 4, 1e28m)), a => a.Update(Make.Bar(5, 5, 5)));
    }

    [Fact]
    public void Issue4495_Previous_Donchian_range_does_not_publish_a_failed_step()
    {
        Compare(() => new DonchianChannel(2, excludeCurrent: true),
            a => { a.Update(8, 2); a.Update(12, -5e28m); },
            a => Assert.Throws<OverflowException>(() => a.Update(90, -4e28m)),
            a => (a.Lower, a.Middle, a.Upper), a => a.Update(10, 0), a => a.Update(9, 0));
    }

    [Fact]
    public void Issue4497_Stochastic_K_and_D_reject_a_partial_candle()
    {
        Compare(() => new Stochastics(2, 2), a => a.Update(10, -5e28m, 4),
            a => Assert.Throws<OverflowException>(() => a.Update(90, -4e28m, 3)), a => (a.ValueK, a.ValueD),
            a => a.Update(9, 0, 4), a => a.Update(8, 0, 4), a => a.Update(7, 0, 4));
    }

    [Fact]
    public void Issue4499_Chande_keeps_the_last_successful_close()
    {
        Compare(() => new ChandeMomentumOscillator(3), a => Prices(a, 6e28m, 0, 4e28m),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(0)), a => a.Value, a => a.UpdateRaw(3e28m), a => a.UpdateRaw(2e28m));
    }

    [Fact]
    public void Issue4501_Overflowing_double_average_does_not_seed_either_EMA()
    {
        Compare(() => new DoubleExponentialMovingAverage(3), a => Prices(a, 0, 7.6e28m, 7.6e28m),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(7.6e28m)), a => (a.Value, a.Count), a => a.UpdateRaw(0), a => a.UpdateRaw(1));
    }

    [Fact]
    public void Issue4563_Bollinger_bands_publish_a_complete_triplet()
    {
        Compare(() => new BollingerBands(2, 4), a => Prices(a, 2, 2),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(6e28m)),
            a => (a.Middle, a.Lower, a.Upper), a => a.UpdateRaw(3));
    }

    [Fact]
    public void Issue4565_Keltner_smoothing_is_unchanged_after_a_failed_band()
    {
        Compare(() => new KeltnerChannel(2, 5, 2), a => Prices(a, 2, 2),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(6e28m)),
            a => (a.Middle, a.Lower, a.Upper), a => a.UpdateRaw(3));
    }

    [Fact]
    public void Issue4567_Supertrend_does_not_consume_a_rejected_range()
    {
        Compare(() => new Supertrend(2, 10), a => a.Update(Make.Bar(2, 1, 1)),
            a => Assert.Throws<OverflowException>(() => a.Update(Make.Bar(2e28m, 0, 1))),
            a => (a.Direction, a.Value, a.Upper, a.Lower, a.Flipped), a => a.Update(Make.Bar(4, 3, 3)));
    }

    [Fact]
    public void Issue4569_Divergence_rejects_an_unrepresentable_difference()
    {
        Compare(() => new MovingAverageConvergenceDivergence(1, 5, 3), a => a.UpdateRaw(-6e28m),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(7e28m)), a => (a.Value, a.Signal), a => a.UpdateRaw(0), a => a.UpdateRaw(1),
            a => { a.UpdateRaw(2); Assert.False(a.IsInitialized); },
            a => { a.UpdateRaw(3); Assert.True(a.IsInitialized); }, a => a.UpdateRaw(4));
    }

    [Fact]
    public void Issue4573_Cloud_windows_and_displacement_remain_aligned()
    {
        Compare(() => new Ichimoku(2, 2, 2, 1), a => a.Update(Make.Bar(10, -5e28m, 1)),
            a => Assert.Throws<OverflowException>(() => a.Update(Make.Bar(90, -4e28m, 3))), a => (a.SpanAAhead, a.SpanBAhead, a.CloudTop, a.ChikouReference),
            a => a.Update(Make.Bar(11, 0, 4)), a => a.Update(Make.Bar(12, 0, 5)));
    }

    [Fact]
    public void Issue4575_Failed_gain_does_not_replace_the_RSI_anchor()
    {
        Compare(() => new RelativeStrengthIndex(2), a => Prices(a, -6e28m, 0),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(4e28m)), a => a.Value, a => a.UpdateRaw(-1e28m), a => a.UpdateRaw(0));
    }

    [Fact]
    public void Issue4577_First_ready_rate_must_be_representable()
    {
        Compare(() => new RateOfChange(1), a => a.UpdateRaw(1e-28m),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(10m)), a => a.Value, a => a.UpdateRaw(2e-28m), a => a.UpdateRaw(4e-28m));
    }

    [Fact]
    public void Issue4640_A_rejected_first_bar_does_not_change_the_VWAP_session()
    {
        DateOnly today = new(2025, 1, 8);
        Compare(() => new VolumeWeightedAveragePrice(), a => a.UpdateRaw(2, 4, today),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(1e28m, 10, today.AddDays(1))), a => a.Value,
            a => a.UpdateRaw(6, 4, today), a => a.UpdateRaw(3, 1, today.AddDays(1)));
    }

    [Fact]
    public void Issue4643_Hull_averages_start_the_next_step_together()
    {
        Compare(() => new HullMovingAverage(4), a => Prices(a, 5e28m, 0, 1e28m),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(2e28m)), a => (a.Value, a.Count),
            a => a.UpdateRaw(0), a => a.UpdateRaw(0), a => a.UpdateRaw(3));
    }

    [Fact]
    public void Issue4996_Directional_index_uses_the_previous_accepted_bar()
    {
        Compare(() => new AverageDirectionalIndex(2), a => Prices(a, -5e28m, 0),
            a => Assert.Throws<OverflowException>(() => a.UpdateRaw(4e28m)), a => (a.Value, a.PlusDi, a.MinusDi),
            a => a.UpdateRaw(-1e28m), a => a.UpdateRaw(0));
    }

    [Fact]
    public void Issue5000_Large_symmetric_quote_sizes_produce_their_true_weight()
    {
        VolumeWeightedAveragePrice vwap = new();
        vwap.Update(Make.Quote(1m, 1m, 5e28m, 5e28m));
        vwap.Update(Make.Quote(0m, 0m, 1e28m, 1e28m));
        Assert.Equal(5m / 6m, vwap.Value);
    }
}
