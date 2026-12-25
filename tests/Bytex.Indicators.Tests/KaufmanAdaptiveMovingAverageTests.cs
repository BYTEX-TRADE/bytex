using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Kaufman's Adaptive Moving Average (Perry J. Kaufman):
//   Change(t)     = |P(t) - P(t - n)|
//   Volatility(t) = Sum_{i=0..n-1} |P(t - i) - P(t - i - 1)|
//   ER(t)         = Volatility(t) == 0 ? 0 : Change(t) / Volatility(t)
//   SC(t)         = (ER(t) * (2/(fast+1) - 2/(slow+1)) + 2/(slow+1))^2
//   KAMA(t)       = KAMA(t-1) + SC(t) * (P(t) - KAMA(t-1)), seeded from P(n-1) at first full window t = n
public class KaufmanAdaptiveMovingAverageTests
{
    private static (decimal[] Kama, decimal[] Er) ReferenceKama(decimal[] prices, int period, int fastPeriod, int slowPeriod)
    {
        decimal fastAlpha = 2m / (fastPeriod + 1m);
        decimal slowAlpha = 2m / (slowPeriod + 1m);
        decimal[] kama = new decimal[prices.Length];
        decimal[] erOut = new decimal[prices.Length];

        decimal prevKama = 0m;
        bool initialized = false;

        for (int t = period; t < prices.Length; t++)
        {
            decimal change = Math.Abs(prices[t] - prices[t - period]);
            decimal volatility = 0m;
            for (int k = t - period + 1; k <= t; k++)
            {
                volatility += Math.Abs(prices[k] - prices[k - 1]);
            }

            decimal er = volatility == 0m ? 0m : change / volatility;
            decimal scRoot = er * (fastAlpha - slowAlpha) + slowAlpha;
            decimal sc = scRoot * scRoot;
            decimal prior = initialized ? prevKama : prices[t - 1];
            decimal next = prior + sc * (prices[t] - prior);

            kama[t] = next;
            erOut[t] = er;
            prevKama = next;
            initialized = true;
        }

        return (kama, erOut);
    }

    [Fact]
    public void Constructor_validates_periods_and_ordering()
    {
        KaufmanAdaptiveMovingAverage defaults = new();
        Assert.Equal(10, defaults.Period);
        Assert.Equal(2, defaults.FastPeriod);
        Assert.Equal(30, defaults.SlowPeriod);
        Assert.Equal("KAMA(10,2,30)", defaults.Name);

        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(0)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 0, 30)).ParamName);
        Assert.Equal("slowPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 2, 0)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 15, 10)).ParamName);

        // Equal fast and slow periods are valid (degenerate fixed-SC case).
        KaufmanAdaptiveMovingAverage equal = new(4, 5, 5);
        Assert.Equal("KAMA(4,5,5)", equal.Name);
    }

    [Fact]
    public void Matches_independent_from_scratch_reference_across_full_close_series()
    {
        const int period = 5;
        const int fast = 2;
        const int slow = 15;
        decimal[] closes = Series.Bars.Select(b => b.Close).ToArray();
        (decimal[] expectedKama, decimal[] expectedEr) = ReferenceKama(closes, period, fast, slow);

        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            Assert.True(kama.HasInputs);

            if (i < period)
            {
                Assert.False(kama.IsInitialized);
                Assert.Equal(0m, kama.Value);
                Assert.Equal(0m, kama.EfficiencyRatio);
            }
            else
            {
                Assert.True(kama.IsInitialized);
                Check.Close(expectedKama[i], kama.Value, 0.000000000001m, $"bar {i} Value");
                Check.Close(expectedEr[i], kama.EfficiencyRatio, 0.000000000001m, $"bar {i} ER");
                Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
            }
        }
    }

    [Fact]
    public void Hand_derived_exact_rational_sequence_matches_to_exact_decimal()
    {
        // Choose fast=3 (fastAlpha = 2/4 = 0.5) and slow=9 (slowAlpha = 2/10 = 0.2), period=2:
        // Prices: [100, 102, 104, 102, 106]
        // t=2 (P=104): change=|104-100|=4, vol=|102-100|+|104-102|=4 => ER=1
        //   scRoot = 1*(0.5-0.2)+0.2 = 0.5 => SC = 0.25
        //   prior = P[1] = 102 => KAMA = 102 + 0.25*(104 - 102) = 102.5
        // t=3 (P=102): change=|102-102|=0, vol=|104-102|+|102-104|=4 => ER=0
        //   scRoot = 0.2 => SC = 0.04
        //   KAMA = 102.5 + 0.04*(102 - 102.5) = 102.5 - 0.02 = 102.48
        // t=4 (P=106): change=|106-104|=2, vol=|102-104|+|106-102|=6 => ER=1/3
        //   scRoot = (1/3)*0.3 + 0.2 = 0.3 => SC = 0.09
        //   KAMA = 102.48 + 0.09*(106 - 102.48) = 102.48 + 0.3168 = 102.7968
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 3, slowPeriod: 9);

        kama.UpdateRaw(100m);
        kama.UpdateRaw(102m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(104m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(102.5m, kama.Value);

        kama.UpdateRaw(102m);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(102.48m, kama.Value);

        kama.UpdateRaw(106m);
        Check.Close(1m / 3m, kama.EfficiencyRatio);
        Check.Close(102.7968m, kama.Value);
    }

    [Fact]
    public void Flat_series_produces_zero_efficiency_ratio_and_stays_exact()
    {
        KaufmanAdaptiveMovingAverage kama = new(3, 2, 30);
        decimal constant = 42.125m;

        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(constant);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(constant, kama.Value);
    }

    [Fact]
    public void Monotonic_trend_has_efficiency_ratio_one_and_adapts_faster_than_choppy_sideways_tape()
    {
        // Pure trend: ER = 1, smoothing constant = fastAlpha^2 = (2/3)^2 = 4/9.
        KaufmanAdaptiveMovingAverage trending = new(4, 2, 30);
        for (int i = 0; i <= 6; i++)
        {
            trending.UpdateRaw(100m + i * 2m);
        }

        Assert.Equal(1m, trending.EfficiencyRatio);

        // Sideways oscillation returning to start after 4 bars: net change = 0 => ER = 0.
        KaufmanAdaptiveMovingAverage choppy = new(4, 2, 30);
        foreach (decimal p in new[] { 100m, 102m, 100m, 102m, 100m })
        {
            choppy.UpdateRaw(p);
        }

        Assert.True(choppy.IsInitialized);
        Assert.Equal(0m, choppy.EfficiencyRatio);
    }

    [Fact]
    public void Respects_price_type_on_quotes_and_replays_identically_after_reset()
    {
        KaufmanAdaptiveMovingAverage bidKama = new(2, 3, 9, PriceType.Bid);
        bidKama.Update(Make.Quote(bid: 100m, ask: 200m));
        bidKama.Update(Make.Quote(bid: 102m, ask: 200m));
        bidKama.Update(Make.Quote(bid: 104m, ask: 200m));

        Assert.True(bidKama.IsInitialized);
        Assert.Equal(102.5m, bidKama.Value);

        bidKama.Reset();
        Assert.False(bidKama.HasInputs);
        Assert.False(bidKama.IsInitialized);
        Assert.Equal(0m, bidKama.Value);
        Assert.Equal(0m, bidKama.EfficiencyRatio);

        bidKama.Update(Make.Quote(bid: 100m, ask: 200m));
        bidKama.Update(Make.Quote(bid: 102m, ask: 200m));
        bidKama.Update(Make.Quote(bid: 104m, ask: 200m));
        Assert.Equal(102.5m, bidKama.Value);
    }

    [Fact]
    public void Period_one_initializes_on_the_second_input()
    {
        // fast=3 (0.5), slow=9 (0.2), period=1:
        // On bar 2 (100 -> 110): change = 10, vol = 10 => ER = 1 => SC = 0.25 => KAMA = 100 + 2.5 = 102.5
        KaufmanAdaptiveMovingAverage kama = new(1, 3, 9);
        kama.UpdateRaw(100m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(110m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(102.5m, kama.Value);
    }

    [Fact]
    public void Update_is_atomic_on_overflow_and_handles_extreme_magnitudes_and_negative_prices()
    {
        // Atomicity: an overflowing jump leaves prior Value, ER, and window state intact.
        KaufmanAdaptiveMovingAverage atomic = new(2, 3, 9);
        atomic.UpdateRaw(100m);
        atomic.UpdateRaw(102m);
        atomic.UpdateRaw(104m);
        Assert.Equal(102.5m, atomic.Value);
        Assert.Equal(1m, atomic.EfficiencyRatio);

        Assert.Throws<OverflowException>(() => atomic.UpdateRaw(-decimal.MaxValue));
        Assert.Equal(102.5m, atomic.Value);
        Assert.Equal(1m, atomic.EfficiencyRatio);

        // Next valid update matches the uninterrupted sequence [100, 102, 104, 102].
        atomic.UpdateRaw(102m);
        Assert.Equal(0m, atomic.EfficiencyRatio);
        Assert.Equal(102.48m, atomic.Value);

        // Tiny sub-unit magnitudes and negative prices.
        KaufmanAdaptiveMovingAverage tiny = new(2, 3, 9);
        foreach (decimal p in new[] { 1e-18m, 2e-18m, 3e-18m })
        {
            tiny.UpdateRaw(p);
        }

        Assert.Equal(1m, tiny.EfficiencyRatio);
        Check.Close(2.25e-18m, tiny.Value, 1e-26m);

        KaufmanAdaptiveMovingAverage neg = new(2, 3, 9);
        foreach (decimal p in new[] { -100m, -102m, -104m })
        {
            neg.UpdateRaw(p);
        }

        Assert.Equal(1m, neg.EfficiencyRatio);
        Assert.Equal(-102.5m, neg.Value);
    }

    [Fact]
    public void Flat_to_trend_to_flat_transitions_er_cleanly_and_fast_equals_slow_is_fixed_sc()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 3, 9);
        kama.UpdateRaw(50m);
        kama.UpdateRaw(50m);
        kama.UpdateRaw(50m);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(50m, kama.Value);

        // Jump up -> ER = 1
        kama.UpdateRaw(54m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(51m, kama.Value);

        // Flat again for 2 bars -> window volatility returns to 0 -> ER = 0
        kama.UpdateRaw(54m);
        kama.UpdateRaw(54m);
        Assert.Equal(0m, kama.EfficiencyRatio);

        // fast == slow == 3 => fastAlpha = slowAlpha = 0.5 => SC = 0.25 regardless of ER
        KaufmanAdaptiveMovingAverage fixedSc = new(2, 3, 3);
        fixedSc.UpdateRaw(100m);
        fixedSc.UpdateRaw(104m);
        fixedSc.UpdateRaw(100m); // ER = 0, but SC is still 0.25 => 104 + 0.25*(100 - 104) = 103
        Assert.Equal(0m, fixedSc.EfficiencyRatio);
        Assert.Equal(103m, fixedSc.Value);
    }

    [Fact]
    public void Factory_supports_partial_parameters_and_rejects_invalid_ordering_and_inputs_cover_bars_and_trades()
    {
        BuiltinIndicatorFactory factory = new();
        KaufmanAdaptiveMovingAverage partial = Assert.IsType<KaufmanAdaptiveMovingAverage>(
            factory.Create("KAMA", new Dictionary<string, string> { ["fast"] = "4" }));
        Assert.Equal("KAMA(10,4,30)", partial.Name);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            factory.Create("KAMA", new Dictionary<string, string> { ["fast"] = "20", ["slow"] = "10" }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            factory.Create("KAMA", new Dictionary<string, string> { ["period"] = "0" }));

        KaufmanAdaptiveMovingAverage fromBars = new(2, 3, 9);
        fromBars.Update(Make.Bar(105m, 95m, 100m));
        fromBars.Update(Make.Bar(106m, 98m, 102m));
        fromBars.Update(Make.Bar(108m, 100m, 104m));
        Assert.Equal(102.5m, fromBars.Value);

        KaufmanAdaptiveMovingAverage fromTrades = new(2, 3, 9);
        fromTrades.Update(Make.Trade(100m));
        fromTrades.Update(Make.Trade(102m));
        fromTrades.Update(Make.Trade(104m));
        Assert.Equal(102.5m, fromTrades.Value);
    }
}
