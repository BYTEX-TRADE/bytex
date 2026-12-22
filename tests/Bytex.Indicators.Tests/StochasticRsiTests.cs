using System.Globalization;
using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Unsmoothed Stochastic RSI (Chande & Kroll, 1994): applies the stochastic formula
// 100 * (RSI - min(RSI)) / (max(RSI) - min(RSI)) to the last lookbackPeriod initialized
// Wilder RSI readings. Because Wilder RSI needs rsiPeriod + 1 prices for its first reading,
// StochasticRsi initializes on bar rsiPeriod + lookbackPeriod. A flat RSI range reports 50.
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_the_hand_computed_wilder_example()
    {
        // Independently derived with exact rational arithmetic (rsiPeriod = 2, lookbackPeriod = 3):
        // closes: 10, 12, 10, 14, 12, 13
        // changes:    +2, -2, +4, -2, +1
        //
        // Bar 3 (close 10): seed avgGain = (2+0)/2 = 1, avgLoss = (0+2)/2 = 1       -> RSI = 50         (window [50])
        // Bar 4 (close 14): avgGain = (1 + 4)/2 = 5/2, avgLoss = (1 + 0)/2 = 1/2    -> RSI = 250/3      (window [50, 250/3])
        // Bar 5 (close 12): avgGain = (5/2 + 0)/2 = 5/4, avgLoss = (1/2 + 2)/2 = 5/4 -> RSI = 50        (window [50, 250/3, 50])
        //   -> min = 50, max = 250/3 -> StochRSI = 100 * (50 - 50) / (100/3) = 0
        // Bar 6 (close 13): avgGain = (5/4 + 1)/2 = 9/8, avgLoss = (5/4 + 0)/2 = 5/8 -> RSI = 450/7     (window [250/3, 50, 450/7])
        //   -> min = 50, max = 250/3 -> StochRSI = 100 * (450/7 - 50) / (100/3) = (100/7) / (100/3) * 100 = 300/7
        StochasticRsi indicator = new(rsiPeriod: 2, lookbackPeriod: 3);

        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        for (int i = 0; i < 4; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.True(indicator.HasInputs);
            Assert.False(indicator.IsInitialized, $"should not be initialized after close {i + 1}");
            Assert.Equal(0m, indicator.Value);
        }

        indicator.UpdateRaw(closes[4]);
        Assert.True(indicator.IsInitialized);
        Check.Close(0m, indicator.Value, because: "fifth close equals the window minimum RSI (50)");

        indicator.UpdateRaw(closes[5]);
        Assert.True(indicator.IsInitialized);
        Check.Close(300m / 7m, indicator.Value, because: "sixth close gives exact rational 300/7");
    }

    [Fact]
    public void Extended_sequence_matches_independent_exact_rational_oracle()
    {
        // Independently verified bar-by-bar with Python fractions.Fraction (rsiPeriod = 3, lookbackPeriod = 4).
        decimal[] closes = [100m, 102m, 101m, 104m, 103m, 106m, 105m, 102m, 100m, 101m, 104m, 108m, 107m, 109m, 105m];
        (bool Initialized, decimal Expected)[] oracle =
        [
            (false, 0m),
            (false, 0m),
            (false, 0m),
            (false, 0m),
            (false, 0m),
            (false, 0m),
            (true, 0m),
            (true, 0m),
            (true, 0m),
            (true, 43500m / 1267m),
            (true, 100m),
            (true, 100m),
            (true, 354659525m / 4981156m),
            (true, 2287892725m / 29057536m),
            (true, 0m),
        ];

        StochasticRsi indicator = new(rsiPeriod: 3, lookbackPeriod: 4);
        for (int i = 0; i < closes.Length; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.Equal(oracle[i].Initialized, indicator.IsInitialized);
            if (oracle[i].Initialized)
            {
                Check.Close(oracle[i].Expected, indicator.Value, because: $"bar {i + 1}");
            }
            else
            {
                Assert.Equal(0m, indicator.Value);
            }
        }
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    [InlineData(7, 1)]
    [InlineData(1, 5)]
    public void Values_match_the_naive_reference_on_the_forty_bar_series(int rsiPeriod, int lookbackPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.StochasticRsi(closes, rsiPeriod, lookbackPeriod);
        StochasticRsi indicator = new(rsiPeriod, lookbackPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, indicator.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, indicator.Value, because: $"({rsiPeriod},{lookbackPeriod}) index {i}");
                Assert.InRange(indicator.Value, 0m, 100m);
            }
        }
    }

    [Theory]
    [InlineData(1, 1, 2)]
    [InlineData(2, 3, 5)]
    [InlineData(5, 4, 9)]
    [InlineData(14, 14, 28)]
    public void It_initializes_on_exact_bar_rsiPeriod_plus_lookbackPeriod(int rsiPeriod, int lookbackPeriod, int expectedBar)
    {
        StochasticRsi indicator = new(rsiPeriod, lookbackPeriod);

        for (int i = 0; i < expectedBar - 1; i++)
        {
            indicator.UpdateRaw(Series.Closes[i]);
            Assert.False(indicator.IsInitialized, $"after {i + 1} prices");
        }

        indicator.UpdateRaw(Series.Closes[expectedBar - 1]);
        Assert.True(indicator.IsInitialized, $"after {expectedBar} prices");
    }

    [Fact]
    public void A_flat_price_series_has_flat_rsi_and_reports_the_50_midpoint()
    {
        StochasticRsi indicator = new(rsiPeriod: 4, lookbackPeriod: 3);
        for (int i = 0; i < 12; i++)
        {
            indicator.UpdateRaw(100m);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
    }

    [Fact]
    public void Strictly_rising_and_strictly_falling_series_produce_flat_rsi_windows_and_report_50()
    {
        StochasticRsi rising = new(rsiPeriod: 3, lookbackPeriod: 3);
        StochasticRsi falling = new(rsiPeriod: 3, lookbackPeriod: 3);
        for (int i = 1; i <= 10; i++)
        {
            rising.UpdateRaw(i * 10m);
            falling.UpdateRaw((20 - i) * 10m);
        }

        Assert.True(rising.IsInitialized);
        Assert.Equal(50m, rising.Value);
        Assert.True(falling.IsInitialized);
        Assert.Equal(50m, falling.Value);
    }

    [Fact]
    public void A_lookback_of_one_always_has_a_flat_range_and_reports_50()
    {
        StochasticRsi indicator = new(rsiPeriod: 3, lookbackPeriod: 1);
        for (int i = 0; i < 15; i++)
        {
            indicator.UpdateRaw(Series.Closes[i]);
            if (indicator.IsInitialized)
            {
                Assert.Equal(50m, indicator.Value);
            }
        }

        Assert.True(indicator.IsInitialized);
    }

    [Fact]
    public void Negative_and_sub_unit_prices_preserve_exact_ratios()
    {
        // Shift the spec sequence into negative territory and also scale by 1e-24;
        // RSI depends only on price differences, so StochasticRsi must be translation- and scale-invariant.
        decimal[] baseCloses = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRsi shifted = new(2, 3);
        StochasticRsi tiny = new(2, 3);

        foreach (decimal c in baseCloses)
        {
            shifted.UpdateRaw(c - 1000m);
            tiny.UpdateRaw(c * 1e-24m);
        }

        Check.Close(300m / 7m, shifted.Value);
        Check.Close(300m / 7m, tiny.Value);
    }

    [Fact]
    public void Large_magnitude_prices_stay_bounded_and_do_not_overflow()
    {
        decimal[] baseCloses = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRsi huge = new(2, 3);
        foreach (decimal c in baseCloses)
        {
            huge.UpdateRaw(c * 1e24m);
        }

        Assert.True(huge.IsInitialized);
        Check.Close(300m / 7m, huge.Value);
    }

    [Fact]
    public void Rsi_period_one_tracks_up_flat_and_down_rsi_swings_within_0_to_100()
    {
        // With rsiPeriod = 1, Wilder RSI initializes on bar 2 (up -> 100, flat -> 50, down -> 0):
        // bar 1: 100 (seed)
        // bar 2: 110 (+10 -> RSI = 100)
        // bar 3: 105 (-5  -> RSI = 0)
        // bar 4: 100 (-5  -> RSI = 0;   window [100, 0, 0]   -> StochRSI = 0)
        // bar 5: 100 (0   -> RSI = 50;  window [0, 0, 50]    -> StochRSI = 100)
        // bar 6: 120 (+20 -> RSI = 100; window [0, 50, 100]  -> StochRSI = 100)
        // bar 7: 120 (0   -> RSI = 50;  window [50, 100, 50] -> StochRSI = 0)
        // bar 8: 130 (+10 -> RSI = 100; window [100, 50, 100]-> StochRSI = 100)
        // bar 9: 140 (+10 -> RSI = 100; window [50, 100, 100]-> StochRSI = 100)
        // bar 10:150 (+10 -> RSI = 100; window [100,100,100] -> flat -> StochRSI = 50)
        StochasticRsi indicator = new(rsiPeriod: 1, lookbackPeriod: 3);
        (decimal Price, bool Ready, decimal Expected)[] steps =
        [
            (100m, false, 0m),
            (110m, false, 0m),
            (105m, false, 0m),
            (100m, true, 0m),
            (100m, true, 100m),
            (120m, true, 100m),
            (120m, true, 0m),
            (130m, true, 100m),
            (140m, true, 100m),
            (150m, true, 50m),
        ];

        foreach ((decimal price, bool ready, decimal expected) in steps)
        {
            indicator.UpdateRaw(price);
            Assert.Equal(ready, indicator.IsInitialized);
            Assert.Equal(expected, indicator.Value);
        }
    }

    [Fact]
    public void Every_initialized_value_stays_within_0_and_100()
    {
        StochasticRsi indicator = new(rsiPeriod: 3, lookbackPeriod: 5);
        foreach (Ohlcv bar in Series.Bars)
        {
            indicator.Update(Make.Bar(bar));
            if (indicator.IsInitialized)
            {
                Assert.InRange(indicator.Value, 0m, 100m);
            }
        }

        // Violent alternating moves after the regular series must still remain strictly within [0, 100].
        for (int i = 0; i < 10; i++)
        {
            indicator.UpdateRaw(i % 2 == 0 ? 1m : 1_000_000m);
            Assert.InRange(indicator.Value, 0m, 100m);
        }
    }

    [Fact]
    public void It_recovers_cleanly_after_a_long_flat_tail()
    {
        // Follows IndicatorArithmeticTests.Rsi_recovers_after_a_long_flat_loss_tail:
        // long flat loss tail leaves window [0, 0, 0] -> StochRSI = 50;
        // rebound (+27) spikes RSI to 100, window [0, 0, 100] -> StochRSI = 100;
        // pullback (-18) moves RSI to 50, window [0, 100, 50] -> StochRSI = 50;
        // further drop (-9) evicts the stale 0, window [100, 50, 400/11] -> StochRSI = 0.
        StochasticRsi indicator = new(rsiPeriod: 3, lookbackPeriod: 3);
        indicator.UpdateRaw(60001m);
        for (int i = 0; i < 200; i++)
        {
            indicator.UpdateRaw(60000m);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);

        indicator.UpdateRaw(60027m);
        Assert.Equal(100m, indicator.Value);

        indicator.UpdateRaw(60009m);
        Assert.Equal(50m, indicator.Value);

        indicator.UpdateRaw(60000m);
        Assert.Equal(0m, indicator.Value);
    }

    [Fact]
    public void Flat_prices_after_an_initial_move_keep_rsi_constant_and_report_50_without_drift()
    {
        // Mirrors IndicatorBoundaryTests.Rsi_preserves_a_ratio_on_flat_prices:
        // RSI holds exact 100/3 across 150 flat bars, so StochasticRsi must never drift off 50.
        StochasticRsi indicator = new(rsiPeriod: 2, lookbackPeriod: 3);
        indicator.UpdateRaw(50m);
        indicator.UpdateRaw(53m);
        for (int i = 0; i < 150; i++)
        {
            indicator.UpdateRaw(47m);
            if (indicator.IsInitialized)
            {
                Assert.Equal(50m, indicator.Value);
            }
        }

        Assert.True(indicator.IsInitialized);
    }

    [Fact]
    public void Sub_unit_1e_minus_28_prices_accumulate_without_underflow()
    {
        // Mirrors IndicatorBoundaryTests.Rsi_accumulates_before_division:
        // rising 1e-28 steps yield RSI = 100 across the seed window; the pullback to 13e-28 drops RSI to 1300/14 -> StochRSI = 0.
        StochasticRsi indicator = new(rsiPeriod: 14, lookbackPeriod: 3);
        for (int i = 0; i <= 16; i++)
        {
            indicator.UpdateRaw(i * 1e-28m);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);

        indicator.UpdateRaw(15e-28m);
        Assert.Equal(0m, indicator.Value);
    }

    [Fact]
    public void Both_periods_are_validated_under_their_own_parameter_names()
    {
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(0, 14)).ParamName);
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(-5, 14)).ParamName);
        Assert.Equal("lookbackPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(14, 0)).ParamName);
        Assert.Equal("lookbackPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(14, -3)).ParamName);
    }

    [Fact]
    public void Bars_and_quotes_honor_price_type_and_match_raw_updates()
    {
        StochasticRsi fromBars = new(2, 3);
        StochasticRsi fromRaw = new(2, 3);
        foreach (Ohlcv bar in Series.Bars.Take(12))
        {
            fromBars.Update(Make.Bar(bar));
            fromRaw.UpdateRaw(bar.Close);
        }

        Assert.Equal(fromRaw.Value, fromBars.Value);

        StochasticRsi bidIndicator = new(2, 3, PriceType.Bid);
        StochasticRsi askIndicator = new(2, 3, PriceType.Ask);
        StochasticRsi midIndicator = new(2, 3, PriceType.Mid);
        StochasticRsi defaultQuoteIndicator = new(2, 3);
        StochasticRsi tradeIndicator = new(2, 3, PriceType.Last);
        StochasticRsi rawBid = new(2, 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        foreach (decimal c in closes)
        {
            bidIndicator.Update(Make.Quote(bid: c, ask: c + 5m));
            askIndicator.Update(Make.Quote(bid: c - 5m, ask: c));
            midIndicator.Update(Make.Quote(bid: c - 2m, ask: c + 2m));
            defaultQuoteIndicator.Update(Make.Quote(bid: c - 2m, ask: c + 2m));
            tradeIndicator.Update(Make.Trade(c));
            rawBid.UpdateRaw(c);
        }

        Check.Close(300m / 7m, bidIndicator.Value);
        Check.Close(300m / 7m, askIndicator.Value);
        Check.Close(300m / 7m, midIndicator.Value);
        Check.Close(300m / 7m, defaultQuoteIndicator.Value);
        Check.Close(300m / 7m, tradeIndicator.Value);
        Assert.Equal(rawBid.Value, bidIndicator.Value);
        Assert.Equal(rawBid.Value, askIndicator.Value);
        Assert.Equal(rawBid.Value, midIndicator.Value);
        Assert.Equal(rawBid.Value, defaultQuoteIndicator.Value);
        Assert.Equal(rawBid.Value, tradeIndicator.Value);
    }

    [Fact]
    public void Reset_clears_inner_rsi_and_rolling_window_completely()
    {
        StochasticRsi indicator = new(2, 3);
        foreach (decimal c in new[] { 100m, 95m, 90m, 85m, 80m, 75m })
        {
            indicator.UpdateRaw(c);
        }

        indicator.Reset();

        Assert.False(indicator.HasInputs);
        Assert.False(indicator.IsInitialized);
        Assert.Equal(0m, indicator.Value);

        foreach (decimal c in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            indicator.UpdateRaw(c);
        }

        Assert.True(indicator.IsInitialized);
        Check.Close(300m / 7m, indicator.Value);
    }

    [Fact]
    public void Factory_creation_is_culture_invariant_and_rejects_invalid_parameters()
    {
        BuiltinIndicatorFactory factory = new();
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            IIndicator created = factory.Create("stochrsi", new Dictionary<string, string>
            {
                ["rsiPeriod"] = "2",
                ["lookbackPeriod"] = "3",
                ["priceType"] = "mid",
            });

            StochasticRsi stochRsi = Assert.IsType<StochasticRsi>(created);
            Assert.Equal("STOCHRSI(2,3)", stochRsi.Name);
            Assert.Equal(2, stochRsi.RsiPeriod);
            Assert.Equal(3, stochRsi.LookbackPeriod);
            Assert.Equal(PriceType.Mid, stochRsi.PriceType);

            Assert.Throws<ArgumentException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["rsiPeriod"] = "1,5" }));
            Assert.Throws<ArgumentException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["lookbackPeriod"] = "?" }));
            Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["lookbackPeriod"] = "0" }));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Rejected_overflow_input_leaves_state_unchanged()
    {
        // Mirrors BatchThreeNumericsTests.Issue4575_Failed_gain_does_not_replace_the_RSI_anchor:
        // an overflowing price difference must not mutate the inner RSI anchor or rolling RSI window.
        StochasticRsi affected = new(rsiPeriod: 2, lookbackPeriod: 3);
        StochasticRsi reference = new(rsiPeriod: 2, lookbackPeriod: 3);

        foreach (decimal seed in new[] { -6e28m, 0m })
        {
            affected.UpdateRaw(seed);
            reference.UpdateRaw(seed);
        }

        Assert.Throws<OverflowException>(() => affected.UpdateRaw(4e28m));
        Assert.Equal(reference.HasInputs, affected.HasInputs);
        Assert.Equal(reference.IsInitialized, affected.IsInitialized);
        Assert.Equal(reference.Value, affected.Value);

        foreach (decimal next in new[] { -1e28m, 0m, 1e28m, -5e27m })
        {
            affected.UpdateRaw(next);
            reference.UpdateRaw(next);
            Assert.Equal(reference.HasInputs, affected.HasInputs);
            Assert.Equal(reference.IsInitialized, affected.IsInitialized);
            Assert.Equal(reference.Value, affected.Value);
        }

        Assert.True(affected.IsInitialized);
    }
}
