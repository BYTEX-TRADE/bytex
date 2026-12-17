using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class RelativeVigorIndexTests
{
    [Fact]
    public void Matches_exact_rational_reference_values_bar_for_bar()
    {
        // Period = 2 -> first SWMA pair on bar 4, first RVI on bar 5, first Signal (and IsInitialized) on bar 8 (period + 6).
        (decimal Open, decimal High, decimal Low, decimal Close)[] bars =
        [
            (100m, 110m, 98m, 106m),   // body = +6, range = 12
            (106m, 114m, 104m, 112m),  // body = +6, range = 10
            (112m, 118m, 108m, 110m),  // body = -2, range = 10
            (110m, 116m, 106m, 114m),  // body = +4, range = 10 -> wBody = 18, wRange = 62
            (114m, 122m, 110m, 120m),  // body = +6, range = 12 -> wBody = 16, wRange = 62 -> RVI5 = 34/124 = 17/62
            (120m, 124m, 112m, 114m),  // body = -6, range = 12 -> wBody = 12, wRange = 66 -> RVI6 = 28/128 = 7/32
            (114m, 118m, 106m, 108m),  // body = -6, range = 12 -> wBody = -2, wRange = 70 -> RVI7 = 10/136 = 5/68
            (108m, 116m, 104m, 114m),  // body = +6, range = 12 -> wBody = -12, wRange = 72 -> RVI8 = -14/142 = -7/71
            (114m, 126m, 114m, 126m),  // body = +12, range = 12 -> wBody = 6, wRange = 72 -> RVI9 = -6/144 = -1/24
        ];

        decimal rvi5 = 17m / 62m;
        decimal rvi6 = 7m / 32m;
        decimal rvi7 = 5m / 68m;
        decimal rvi8 = -7m / 71m;
        decimal rvi9 = -1m / 24m;

        decimal sig8 = (rvi5 + 2m * rvi6 + 2m * rvi7 + rvi8) / 6m;
        decimal sig9 = (rvi6 + 2m * rvi7 + 2m * rvi8 + rvi9) / 6m;

        (bool Initialized, decimal Value, decimal Signal)[] reference =
        [
            (false, 0m, 0m),
            (false, 0m, 0m),
            (false, 0m, 0m),
            (false, 0m, 0m),
            (false, rvi5, 0m),
            (false, rvi6, 0m),
            (false, rvi7, 0m),
            (true, rvi8, sig8),
            (true, rvi9, sig9),
        ];

        RelativeVigorIndex rvi = new(2);

        Assert.Equal("RVI(2)", rvi.Name);
        Assert.Equal(2, rvi.Period);

        for (int i = 0; i < bars.Length; i++)
        {
            (decimal o, decimal h, decimal l, decimal c) = bars[i];
            rvi.Update(o, h, l, c);

            Assert.True(rvi.HasInputs);
            Assert.Equal(reference[i].Initialized, rvi.IsInitialized);
            Check.Close(reference[i].Value, rvi.Value, because: $"Value on bar {i + 1}");
            Check.Close(reference[i].Signal, rvi.Signal, because: $"Signal on bar {i + 1}");
            Check.Close(reference[i].Value - reference[i].Signal, rvi.Histogram, because: $"Histogram on bar {i + 1}");
        }
    }

    [Fact]
    public void Full_body_bullish_and_bearish_bars_hit_exact_unit_extremes()
    {
        RelativeVigorIndex bullish = new(4);
        RelativeVigorIndex bearish = new(4);

        for (int i = 0; i < 12; i++)
        {
            decimal basePrice = 100m + i * 5m;
            bullish.Update(open: basePrice, high: basePrice + 10m, low: basePrice, close: basePrice + 10m);
            bearish.Update(open: basePrice + 10m, high: basePrice + 10m, low: basePrice, close: basePrice);
        }

        Assert.True(bullish.IsInitialized);
        Assert.Equal(1m, bullish.Value);
        Assert.Equal(1m, bullish.Signal);
        Assert.Equal(0m, bullish.Histogram);

        Assert.True(bearish.IsInitialized);
        Assert.Equal(-1m, bearish.Value);
        Assert.Equal(-1m, bearish.Signal);
        Assert.Equal(0m, bearish.Histogram);
    }

    [Fact]
    public void Flat_zero_range_bars_report_zero_without_dividing_by_zero()
    {
        RelativeVigorIndex rvi = new(4);

        for (int i = 0; i < 12; i++)
        {
            rvi.Update(open: 100m, high: 100m, low: 100m, close: 100m);
        }

        Assert.True(rvi.IsInitialized);
        Assert.Equal(0m, rvi.Value);
        Assert.Equal(0m, rvi.Signal);
        Assert.Equal(0m, rvi.Histogram);
    }

    [Fact]
    public void Stays_bounded_within_minus_one_and_one_on_real_bar_series()
    {
        RelativeVigorIndex rvi = new(6);

        foreach (Ohlcv bar in Series.Bars)
        {
            rvi.Update(Make.Bar(bar));
            if (rvi.IsInitialized)
            {
                Assert.InRange(rvi.Value, -1m, 1m);
                Assert.InRange(rvi.Signal, -1m, 1m);
                Assert.Equal(rvi.Value - rvi.Signal, rvi.Histogram);
            }
        }

        Assert.True(rvi.IsInitialized);
    }

    [Fact]
    public void Respects_price_shift_and_positive_scale_invariance()
    {
        const decimal shift = 10_000m;
        const decimal scale = 3.5m;
        RelativeVigorIndex baseline = new(6);
        RelativeVigorIndex shifted = new(6);
        RelativeVigorIndex scaled = new(6);

        foreach (Ohlcv bar in Series.Bars)
        {
            baseline.Update(bar.Open, bar.High, bar.Low, bar.Close);
            shifted.Update(bar.Open + shift, bar.High + shift, bar.Low + shift, bar.Close + shift);
            scaled.Update(bar.Open * scale, bar.High * scale, bar.Low * scale, bar.Close * scale);

            if (baseline.IsInitialized)
            {
                Assert.Equal(baseline.Value, shifted.Value);
                Assert.Equal(baseline.Signal, shifted.Signal);
                Assert.Equal(baseline.Histogram, shifted.Histogram);

                Check.Close(baseline.Value, scaled.Value);
                Check.Close(baseline.Signal, scaled.Signal);
                Check.Close(baseline.Histogram, scaled.Histogram);
            }
        }
    }

    [Fact]
    public void Refuses_raw_values_quotes_and_trades()
    {
        RelativeVigorIndex rvi = new();

        Assert.Throws<NotSupportedException>(() => rvi.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => rvi.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => rvi.Update(Make.Trade(100m)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-5)]
    public void Rejects_non_positive_periods(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RelativeVigorIndex(period));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        RelativeVigorIndex rvi = new(5);

        List<(decimal Value, decimal Signal, decimal Histogram)> first = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            rvi.Update(Make.Bar(bar));
            first.Add((rvi.Value, rvi.Signal, rvi.Histogram));
        }

        rvi.Reset();
        Assert.False(rvi.HasInputs);
        Assert.False(rvi.IsInitialized);
        Assert.Equal(0m, rvi.Value);
        Assert.Equal(0m, rvi.Signal);
        Assert.Equal(0m, rvi.Histogram);

        List<(decimal Value, decimal Signal, decimal Histogram)> second = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            rvi.Update(Make.Bar(bar));
            second.Add((rvi.Value, rvi.Signal, rvi.Histogram));
        }

        Assert.Equal(first, second);
    }
}
