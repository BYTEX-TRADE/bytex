using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Xunit;

namespace Newgodev.Strategies.FundingDispersionCarry.Tests;

public sealed class FundingDispersionCarryTests
{
    private static readonly Venue Binance = new("BINANCE");

    private static readonly string[] TestSymbols =
    [
        "BTCUSDT", "ETHUSDT", "SOLUSDT", "BNBUSDT",
        "XRPUSDT", "ADAUSDT", "DOGEUSDT", "LINKUSDT",
    ];

    private static MarketKey Key(string raw) => MarketKey.Parse($"bx-market:v2/BINANCE/{raw}-PERP");

    private static CandleSeries Series(string raw) => CandleSeries.Parse($"bx-candle:v2/BINANCE/{raw}-PERP/hour/4/last/provider");

    private static CryptoPerpetual MakePerp(string raw, decimal tick = 0.01m, byte pricePrec = 2, decimal step = 0.001m, byte sizePrec = 3) => new(new InstrumentSpec
    {
        Id = Key(raw),
        RawSymbol = new Symbol(raw),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(raw.Replace("USDT", string.Empty, StringComparison.Ordinal)),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = pricePrec,
        SizePrecision = sizePrec,
        PriceIncrement = new Price(tick, pricePrec),
        SizeIncrement = new Quantity(step, sizePrec),
        MinQuantity = new Quantity(step, sizePrec),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MaxLeverage = 20m,
    });

    [Fact]
    public void DecimalSqrt_matches_analytical_identities_across_scales()
    {
        Assert.Equal(0m, FundingDispersionMath.ComputeDecimalSqrt(0m));
        Assert.Equal(0m, FundingDispersionMath.ComputeDecimalSqrt(-9m));
        Assert.Equal(1m, FundingDispersionMath.ComputeDecimalSqrt(1m));
        Assert.True(Math.Abs(FundingDispersionMath.ComputeDecimalSqrt(16m) - 4m) < 1e-18m);
        Assert.True(Math.Abs(FundingDispersionMath.ComputeDecimalSqrt(0.0004m) - 0.02m) < 1e-18m);
        Assert.True(Math.Abs(FundingDispersionMath.ComputeDecimalSqrt(0.0000000001m) - 0.00001m) < 1e-18m);
        Assert.True(Math.Abs(FundingDispersionMath.ComputeDecimalSqrt(10_000_000_000_000_000m) - 100_000_000m) < 1e-10m);
    }

    [Fact]
    public void UpdateEma_and_BlendedFunding_converge_cleanly_in_pure_decimal()
    {
        decimal? ema = null;
        ema = FundingDispersionMath.UpdateEma(ema, 0.00010m, 9);
        Assert.Equal(0.00010m, ema);

        // alpha = 2 / (9 + 1) = 0.2 -> 0.00010 + 0.2 * (0.00060 - 0.00010) = 0.00020.
        ema = FundingDispersionMath.UpdateEma(ema, 0.00060m, 9);
        Assert.Equal(0.00020m, ema);

        decimal blended = FundingDispersionMath.ComputeBlendedFunding(0.00040m, 0.00010m, 0.60m);
        Assert.Equal(0.00028m, blended);

        Assert.Throws<ArgumentOutOfRangeException>(() => FundingDispersionMath.UpdateEma(null, 0.0001m, 0));
    }

    [Fact]
    public void UpdateAtr_tracks_true_range_with_and_without_previous_close_gaps()
    {
        decimal atr1 = FundingDispersionMath.UpdateAtr(null, high: 105m, low: 95m, previousClose: null, period: 4);
        Assert.Equal(10m, atr1);

        // Gap up from prevClose 100 to [112, 118]: TR = max(6, |118 - 100|, |112 - 100|) = 18.
        // Wilder smoothing: ((10 * 3) + 18) / 4 = 12.
        decimal atr2 = FundingDispersionMath.UpdateAtr(atr1, high: 118m, low: 112m, previousClose: 100m, period: 4);
        Assert.Equal(12m, atr2);

        Assert.Throws<ArgumentOutOfRangeException>(() => FundingDispersionMath.UpdateAtr(null, 10m, 9m, null, 0));
    }

    [Fact]
    public void RealizedVolatility_computes_exact_simple_return_std_and_rejects_short_or_flat_series()
    {
        Assert.Equal(0m, FundingDispersionMath.ComputeRealizedVolatility([100m, 101m], 4));

        decimal[] flat = [100m, 100m, 100m, 100m, 100m];
        Assert.Equal(0m, FundingDispersionMath.ComputeRealizedVolatility(flat, 4));

        // Alternating +2% / -2% simple returns over 4 steps.
        decimal[] closes = [100m, 102m, 99.96m, 101.9592m, 99.920016m];
        decimal vol = FundingDispersionMath.ComputeRealizedVolatility(closes, 4);
        // Mean = 0, sumSq = 4 * 0.0004 = 0.0016, variance = 0.0016 / 3, std = sqrt(0.0016 / 3) ~ 0.023094010767585.
        Assert.True(Math.Abs(vol - 0.023094010767585m) < 1e-12m);
    }

    [Fact]
    public void ClassifyWickClimax_vetoes_new_short_on_capitulation_flush_wick_and_squeeze_body()
    {
        // Hammer capitulation wick: range = 20 >= 2.5 * ATR(5)=12.5, lowerWick = 14 (70% >= 50%).
        WickClimaxSignal hammer = FundingDispersionMath.ClassifyWickClimax(
            open: 116m, high: 120m, low: 100m, close: 118m,
            atr: 5m, rangeAtrMult: 2.5m, wickDominanceRatio: 0.50m, climaxBodyRatio: 0.60m);
        Assert.True(hammer.VetoNewShort);
        Assert.False(hammer.VetoNewLong);

        // Explosive short-squeeze impulse: range = 20, bullish body = +16 (80% >= 60%).
        WickClimaxSignal squeeze = FundingDispersionMath.ClassifyWickClimax(
            open: 102m, high: 120m, low: 100m, close: 118m,
            atr: 5m, rangeAtrMult: 2.5m, wickDominanceRatio: 0.50m, climaxBodyRatio: 0.60m);
        Assert.True(squeeze.VetoNewShort);
        Assert.False(squeeze.VetoNewLong);
    }

    [Fact]
    public void ClassifyWickClimax_vetoes_new_long_on_blowoff_top_wick_and_waterfall_crash_body()
    {
        // Shooting-star blow-off top: range = 20, upperWick = 14 (70% >= 50%).
        WickClimaxSignal blowoff = FundingDispersionMath.ClassifyWickClimax(
            open: 104m, high: 120m, low: 100m, close: 102m,
            atr: 5m, rangeAtrMult: 2.5m, wickDominanceRatio: 0.50m, climaxBodyRatio: 0.60m);
        Assert.True(blowoff.VetoNewLong);
        Assert.False(blowoff.VetoNewShort);

        // Waterfall crash bar: range = 20, bearish body = -16 (80% >= 60%).
        WickClimaxSignal waterfall = FundingDispersionMath.ClassifyWickClimax(
            open: 118m, high: 120m, low: 100m, close: 102m,
            atr: 5m, rangeAtrMult: 2.5m, wickDominanceRatio: 0.50m, climaxBodyRatio: 0.60m);
        Assert.True(waterfall.VetoNewLong);
        Assert.False(waterfall.VetoNewShort);
    }

    [Fact]
    public void ClassifyWickClimax_ignores_normal_range_candles_and_invalid_atr()
    {
        WickClimaxSignal quiet = FundingDispersionMath.ClassifyWickClimax(
            open: 100m, high: 108m, low: 100m, close: 107m,
            atr: 5m, rangeAtrMult: 2.5m, wickDominanceRatio: 0.50m, climaxBodyRatio: 0.60m);
        Assert.False(quiet.VetoNewLong);
        Assert.False(quiet.VetoNewShort);

        WickClimaxSignal zeroAtr = FundingDispersionMath.ClassifyWickClimax(
            open: 100m, high: 150m, low: 100m, close: 149m,
            atr: 0m, rangeAtrMult: 2.5m, wickDominanceRatio: 0.50m, climaxBodyRatio: 0.60m);
        Assert.False(zeroAtr.VetoNewLong);
        Assert.False(zeroAtr.VetoNewShort);
    }

    [Fact]
    public void DeterministicPermute_is_reproducible_seed_sensitive_and_preserves_multiset()
    {
        decimal[] input = [0.0001m, 0.0002m, 0.0003m, 0.0004m, 0.0005m, 0.0006m, 0.0007m, 0.0008m];
        decimal[] runA = FundingDispersionMath.DeterministicPermute(input, seed: 7, stepIndex: 3);
        decimal[] runB = FundingDispersionMath.DeterministicPermute(input, seed: 7, stepIndex: 3);
        decimal[] diffSeed = FundingDispersionMath.DeterministicPermute(input, seed: 8, stepIndex: 3);

        Assert.Equal(runA, runB);
        Assert.False(runA.SequenceEqual(diffSeed));
        Assert.Equal(input.OrderBy(x => x), runA.OrderBy(x => x));
    }

    [Fact]
    public void DollarNeutralFundingWeights_longs_lowest_funding_shorts_highest_funding_with_exact_zero_net()
    {
        FundingAssetSnapshot[] snaps =
        [
            new(Key("BTCUSDT"), true, true, 0, 60000m, -0.00030m, 0.02m, false, false),
            new(Key("ETHUSDT"), true, true, 0, 3000m, -0.00010m, 0.02m, false, false),
            new(Key("SOLUSDT"), true, true, 0, 150m, 0.00005m, 0.02m, false, false),
            new(Key("BNBUSDT"), true, true, 0, 500m, 0.00006m, 0.02m, false, false),
            new(Key("XRPUSDT"), true, true, 0, 0.60m, 0.00030m, 0.02m, false, false),
            new(Key("ADAUSDT"), true, true, 0, 0.50m, 0.00050m, 0.02m, false, false),
        ];

        WeightAllocationResult res = FundingDispersionMath.ComputeDollarNeutralFundingWeights(
            snaps, useFundingSignal: true, legsPerSide: 2, minActiveLegsPerSide: 2,
            minFundingSpread8h: 0.00010m, carryHysteresis8h: 0m,
            targetGrossExposure: 1.60m, maxSingleAssetWeight: 0.50m, minRealizedVolFloor: 0.005m, exposureScale: 1.0m);

        Assert.True(res.PassedDispersionHurdle);
        Assert.Equal(2, res.LongCount);
        Assert.Equal(2, res.ShortCount);
        Assert.True(res.Weights[Key("BTCUSDT")] > 0m);
        Assert.True(res.Weights[Key("ETHUSDT")] > 0m);
        Assert.Equal(0m, res.Weights[Key("SOLUSDT")]);
        Assert.Equal(0m, res.Weights[Key("BNBUSDT")]);
        Assert.True(res.Weights[Key("XRPUSDT")] < 0m);
        Assert.True(res.Weights[Key("ADAUSDT")] < 0m);
        Assert.True(Math.Abs(res.Weights.Values.Sum()) < 1e-12m);
        Assert.True(Math.Abs(res.Weights.Values.Sum(Math.Abs) - 1.60m) < 1e-9m);
    }

    [Fact]
    public void DollarNeutralFundingWeights_applies_inverse_vol_sizing_and_preserves_zero_net_when_cap_binds()
    {
        // BTC vol 0.005 (10x lower than ETH 0.050) would exceed 0.45 cap without redistribution.
        FundingAssetSnapshot[] snaps =
        [
            new(Key("BTCUSDT"), true, true, 0, 60000m, -0.00040m, 0.005m, false, false),
            new(Key("ETHUSDT"), true, true, 0, 3000m, -0.00020m, 0.050m, false, false),
            new(Key("SOLUSDT"), true, true, 0, 150m, 0.00030m, 0.020m, false, false),
            new(Key("BNBUSDT"), true, true, 0, 500m, 0.00050m, 0.020m, false, false),
        ];

        WeightAllocationResult res = FundingDispersionMath.ComputeDollarNeutralFundingWeights(
            snaps, true, legsPerSide: 2, minActiveLegsPerSide: 2,
            minFundingSpread8h: 0.00005m, carryHysteresis8h: 0m,
            targetGrossExposure: 1.60m, maxSingleAssetWeight: 0.45m, minRealizedVolFloor: 0.005m, exposureScale: 1.0m);

        Assert.True(res.PassedDispersionHurdle);
        Assert.Equal(0.45m, res.Weights[Key("BTCUSDT")]);
        Assert.Equal(0.35m, res.Weights[Key("ETHUSDT")]);
        Assert.Equal(-0.40m, res.Weights[Key("SOLUSDT")]);
        Assert.Equal(-0.40m, res.Weights[Key("BNBUSDT")]);
        Assert.True(Math.Abs(res.Weights.Values.Sum()) < 1e-12m);
    }

    [Fact]
    public void DollarNeutralFundingWeights_holds_cash_when_cross_sectional_spread_below_fee_hurdle()
    {
        FundingAssetSnapshot[] compressed =
        [
            new(Key("BTCUSDT"), true, true, 0, 60000m, 0.00010m, 0.02m, false, false),
            new(Key("ETHUSDT"), true, true, 0, 3000m, 0.00011m, 0.02m, false, false),
            new(Key("SOLUSDT"), true, true, 0, 150m, 0.00012m, 0.02m, false, false),
            new(Key("BNBUSDT"), true, true, 0, 500m, 0.00013m, 0.02m, false, false),
        ];

        WeightAllocationResult res = FundingDispersionMath.ComputeDollarNeutralFundingWeights(
            compressed, true, legsPerSide: 2, minActiveLegsPerSide: 2,
            minFundingSpread8h: 0.00008m, carryHysteresis8h: 0m,
            targetGrossExposure: 1.60m, maxSingleAssetWeight: 0.45m, minRealizedVolFloor: 0.005m, exposureScale: 1.0m);

        Assert.False(res.PassedDispersionHurdle);
        Assert.All(res.Weights.Values, w => Assert.Equal(0m, w));
    }

    [Fact]
    public void DollarNeutralFundingWeights_holds_cash_when_useFundingSignal_is_false()
    {
        FundingAssetSnapshot[] snaps =
        [
            new(Key("BTCUSDT"), true, true, 0, 60000m, -0.00050m, 0.02m, false, false),
            new(Key("ETHUSDT"), true, true, 0, 3000m, -0.00030m, 0.02m, false, false),
            new(Key("SOLUSDT"), true, true, 0, 150m, 0.00040m, 0.02m, false, false),
            new(Key("BNBUSDT"), true, true, 0, 500m, 0.00060m, 0.02m, false, false),
        ];

        WeightAllocationResult res = FundingDispersionMath.ComputeDollarNeutralFundingWeights(
            snaps, useFundingSignal: false, legsPerSide: 2, minActiveLegsPerSide: 2,
            minFundingSpread8h: 0.00005m, carryHysteresis8h: 0m,
            targetGrossExposure: 1.60m, maxSingleAssetWeight: 0.45m, minRealizedVolFloor: 0.005m, exposureScale: 1.0m);

        Assert.False(res.PassedDispersionHurdle);
        Assert.All(res.Weights.Values, w => Assert.Equal(0m, w));
    }

    [Fact]
    public void DollarNeutralFundingWeights_respects_wick_veto_on_new_entries_without_churning_incumbents()
    {
        // ADA has highest funding (+0.00080) but ShortVetoed == true and CurrentDirection == 0 (not held) -> must be skipped!
        // XRP has second highest funding (+0.00060), ShortVetoed == true, CurrentDirection == -1 (incumbent short) -> kept!
        FundingAssetSnapshot[] snaps =
        [
            new(Key("BTCUSDT"), true, true, 0, 60000m, -0.00040m, 0.02m, false, false),
            new(Key("ETHUSDT"), true, true, 0, 3000m, -0.00030m, 0.02m, false, false),
            new(Key("SOLUSDT"), true, true, 0, 150m, 0.00030m, 0.02m, false, false),
            new(Key("BNBUSDT"), true, true, 0, 500m, 0.00045m, 0.02m, false, false),
            new(Key("XRPUSDT"), true, true, -1, 0.60m, 0.00060m, 0.02m, false, true),
            new(Key("ADAUSDT"), true, true, 0, 0.50m, 0.00080m, 0.02m, false, true),
        ];

        WeightAllocationResult res = FundingDispersionMath.ComputeDollarNeutralFundingWeights(
            snaps, true, legsPerSide: 2, minActiveLegsPerSide: 2,
            minFundingSpread8h: 0.00005m, carryHysteresis8h: 0m,
            targetGrossExposure: 1.60m, maxSingleAssetWeight: 0.45m, minRealizedVolFloor: 0.005m, exposureScale: 1.0m);

        Assert.True(res.PassedDispersionHurdle);
        Assert.Equal(0m, res.Weights[Key("ADAUSDT")]);
        Assert.True(res.Weights[Key("XRPUSDT")] < 0m);
        Assert.True(res.Weights[Key("BNBUSDT")] < 0m);
        Assert.True(Math.Abs(res.Weights.Values.Sum()) < 1e-12m);
    }

    [Fact]
    public void DollarNeutralFundingWeights_applies_carry_hysteresis_to_suppress_tie_churn()
    {
        // ETH (incumbent long, -0.00020) vs SOL (flat, -0.00022): 0.00002 diff < 0.00005 hysteresis -> keep ETH.
        FundingAssetSnapshot[] snaps =
        [
            new(Key("BTCUSDT"), true, true, 1, 60000m, -0.00040m, 0.02m, false, false),
            new(Key("ETHUSDT"), true, true, 1, 3000m, -0.00020m, 0.02m, false, false),
            new(Key("SOLUSDT"), true, true, 0, 150m, -0.00022m, 0.02m, false, false),
            new(Key("BNBUSDT"), true, true, -1, 500m, 0.00030m, 0.02m, false, false),
            new(Key("XRPUSDT"), true, true, -1, 0.60m, 0.00040m, 0.02m, false, false),
        ];

        WeightAllocationResult res = FundingDispersionMath.ComputeDollarNeutralFundingWeights(
            snaps, true, legsPerSide: 2, minActiveLegsPerSide: 2,
            minFundingSpread8h: 0.00005m, carryHysteresis8h: 0.00005m,
            targetGrossExposure: 1.60m, maxSingleAssetWeight: 0.45m, minRealizedVolFloor: 0.005m, exposureScale: 1.0m);

        Assert.True(res.Weights[Key("ETHUSDT")] > 0m);
        Assert.Equal(0m, res.Weights[Key("SOLUSDT")]);
    }

    [Fact]
    public void DollarNeutralFundingWeights_scales_proportionally_under_drawdown_brake()
    {
        FundingAssetSnapshot[] snaps =
        [
            new(Key("BTCUSDT"), true, true, 0, 60000m, -0.00040m, 0.02m, false, false),
            new(Key("ETHUSDT"), true, true, 0, 3000m, -0.00020m, 0.03m, false, false),
            new(Key("SOLUSDT"), true, true, 0, 150m, 0.00030m, 0.02m, false, false),
            new(Key("BNBUSDT"), true, true, 0, 500m, 0.00050m, 0.03m, false, false),
        ];

        var full = FundingDispersionMath.ComputeDollarNeutralFundingWeights(snaps, true, 2, 2, 0.00005m, 0m, 1.60m, 0.50m, 0.005m, 1.0m);
        var half = FundingDispersionMath.ComputeDollarNeutralFundingWeights(snaps, true, 2, 2, 0.00005m, 0m, 1.60m, 0.50m, 0.005m, 0.5m);

        foreach (MarketKey k in full.Weights.Keys)
        {
            Assert.True(Math.Abs((full.Weights[k] * 0.5m) - half.Weights[k]) < 1e-12m);
        }
    }

    [Fact]
    public void DollarNeutralFundingWeights_permutation_seed_changes_assignment_deterministically()
    {
        FundingAssetSnapshot[] snaps =
        [
            new(Key("BTCUSDT"), true, true, 0, 60000m, -0.00050m, 0.02m, false, false),
            new(Key("ETHUSDT"), true, true, 0, 3000m, -0.00030m, 0.02m, false, false),
            new(Key("SOLUSDT"), true, true, 0, 150m, -0.00010m, 0.02m, false, false),
            new(Key("BNBUSDT"), true, true, 0, 500m, 0.00010m, 0.02m, false, false),
            new(Key("XRPUSDT"), true, true, 0, 0.60m, 0.00030m, 0.02m, false, false),
            new(Key("ADAUSDT"), true, true, 0, 0.50m, 0.00050m, 0.02m, false, false),
        ];

        var p1a = FundingDispersionMath.ComputeDollarNeutralFundingWeights(snaps, true, 2, 2, 0.00005m, 0m, 1.20m, 0.45m, 0.005m, 1.0m, permutationSeed: 42, rebalanceStepIndex: 1);
        var p1b = FundingDispersionMath.ComputeDollarNeutralFundingWeights(snaps, true, 2, 2, 0.00005m, 0m, 1.20m, 0.45m, 0.005m, 1.0m, permutationSeed: 42, rebalanceStepIndex: 1);
        var p2 = FundingDispersionMath.ComputeDollarNeutralFundingWeights(snaps, true, 2, 2, 0.00005m, 0m, 1.20m, 0.45m, 0.005m, 1.0m, permutationSeed: 99, rebalanceStepIndex: 1);

        Assert.True(p1a.PassedDispersionHurdle);
        Assert.Equal(p1a.Weights, p1b.Weights);
        Assert.True(Math.Abs(p1a.Weights.Values.Sum()) < 1e-12m);
        Assert.Contains(p1a.Weights.Keys, k => p1a.Weights[k] != p2.Weights[k]);
    }

    [Fact]
    public void DollarNeutralFundingWeights_tie_breaking_is_canonical_and_order_independent()
    {
        FundingAssetSnapshot a = new(Key("BTCUSDT"), true, true, 0, 60000m, -0.00020m, 0.02m, false, false);
        FundingAssetSnapshot b = new(Key("ETHUSDT"), true, true, 0, 3000m, -0.00020m, 0.02m, false, false);
        FundingAssetSnapshot c = new(Key("SOLUSDT"), true, true, 0, 150m, 0.00020m, 0.02m, false, false);
        FundingAssetSnapshot d = new(Key("BNBUSDT"), true, true, 0, 500m, 0.00020m, 0.02m, false, false);

        var w1 = FundingDispersionMath.ComputeDollarNeutralFundingWeights([a, b, c, d], true, 1, 1, 0.00005m, 0m, 1.0m, 0.60m, 0.005m, 1.0m);
        var w2 = FundingDispersionMath.ComputeDollarNeutralFundingWeights([d, c, b, a], true, 1, 1, 0.00005m, 0m, 1.0m, 0.60m, 0.005m, 1.0m);

        Assert.Equal(w1.Weights, w2.Weights);
    }

    [Fact]
    public void DollarNeutralFundingWeights_excludes_unready_assets_cleanly()
    {
        FundingAssetSnapshot[] snaps =
        [
            new(Key("BTCUSDT"), true, true, 0, 60000m, -0.00030m, 0.02m, false, false),
            new(Key("ETHUSDT"), true, true, 0, 3000m, 0.00030m, 0.02m, false, false),
            new(Key("SOLUSDT"), false, true, 0, 150m, -0.00900m, 0.02m, false, false),
            new(Key("BNBUSDT"), true, false, 0, 500m, 0.00900m, 0.02m, false, false),
        ];

        var res = FundingDispersionMath.ComputeDollarNeutralFundingWeights(snaps, true, 2, 1, 0.00005m, 0m, 1.0m, 0.60m, 0.005m, 1.0m);

        Assert.True(res.PassedDispersionHurdle);
        Assert.Equal(0.50m, res.Weights[Key("BTCUSDT")]);
        Assert.Equal(-0.50m, res.Weights[Key("ETHUSDT")]);
        Assert.Equal(0m, res.Weights[Key("SOLUSDT")]);
        Assert.Equal(0m, res.Weights[Key("BNBUSDT")]);
    }

    [Fact]
    public void DrawdownBrake_and_ShouldRebalance_enforce_hysteresis_and_deadband_rules()
    {
        var ok = FundingDispersionMath.EvaluateDrawdownBrake(100_000m, 100_000m, false, 0.08m, 0.16m, 0.04m, 0.35m);
        Assert.Equal(1m, ok.ExposureScale);
        Assert.False(ok.DefensiveMode);

        // 12% DD is halfway between 8% soft and 16% hard -> scale = 1 - 0.5 * (1 - 0.35) = 0.675.
        var mid = FundingDispersionMath.EvaluateDrawdownBrake(88_000m, 100_000m, false, 0.08m, 0.16m, 0.04m, 0.35m);
        Assert.Equal(0.675m, mid.ExposureScale);
        Assert.False(mid.DefensiveMode);

        var hard = FundingDispersionMath.EvaluateDrawdownBrake(83_000m, 100_000m, false, 0.08m, 0.16m, 0.04m, 0.35m);
        Assert.Equal(0.35m, hard.ExposureScale);
        Assert.True(hard.DefensiveMode);

        var latched = FundingDispersionMath.EvaluateDrawdownBrake(92_000m, 100_000m, true, 0.08m, 0.16m, 0.04m, 0.35m);
        Assert.Equal(0.35m, latched.ExposureScale);
        Assert.True(latched.DefensiveMode);

        var recovered = FundingDispersionMath.EvaluateDrawdownBrake(97_000m, 100_000m, true, 0.08m, 0.16m, 0.04m, 0.35m);
        Assert.Equal(1m, recovered.ExposureScale);
        Assert.False(recovered.DefensiveMode);

        Assert.False(FundingDispersionMath.ShouldRebalance(0m, 0m, 0.03m));
        Assert.True(FundingDispersionMath.ShouldRebalance(0m, 0.01m, 0.03m));
        Assert.True(FundingDispersionMath.ShouldRebalance(0.01m, 0m, 0.03m));
        Assert.True(FundingDispersionMath.ShouldRebalance(0.20m, -0.20m, 0.03m));
        Assert.False(FundingDispersionMath.ShouldRebalance(0.20m, 0.22m, 0.03m));
        Assert.True(FundingDispersionMath.ShouldRebalance(0.20m, 0.24m, 0.03m));
    }

    [Fact]
    public void IsScheduledRebalanceStep_respects_warmup_and_phase_offset_across_full_cycle()
    {
        Assert.False(FundingDispersionMath.IsScheduledRebalanceStep(17, warmupBars: 18, intervalBars: 18, phaseOffsetBars: 0));
        Assert.True(FundingDispersionMath.IsScheduledRebalanceStep(18, warmupBars: 18, intervalBars: 18, phaseOffsetBars: 0));
        Assert.False(FundingDispersionMath.IsScheduledRebalanceStep(18, warmupBars: 18, intervalBars: 18, phaseOffsetBars: 5));
        Assert.True(FundingDispersionMath.IsScheduledRebalanceStep(23, warmupBars: 18, intervalBars: 18, phaseOffsetBars: 5));
        Assert.True(FundingDispersionMath.IsScheduledRebalanceStep(41, warmupBars: 18, intervalBars: 18, phaseOffsetBars: 5));
    }

    [Fact]
    public void ComputePassiveLimitPrice_guarantees_strict_non_crossing_tick_alignment_on_buy_and_sell()
    {
        CryptoPerpetual btc = MakePerp("BTCUSDT", tick: 0.10m, pricePrec: 2);
        Price buyPx = FundingDispersionMath.ComputePassiveLimitPrice(btc, OrderSide.Buy, 50_000.00m, passiveOffsetBps: 8m);
        Price sellPx = FundingDispersionMath.ComputePassiveLimitPrice(btc, OrderSide.Sell, 50_000.00m, passiveOffsetBps: 8m);

        Assert.True(buyPx.Value < 50_000.00m);
        Assert.Equal(49_960.00m, buyPx.Value);
        Assert.True(sellPx.Value > 50_000.00m);
        Assert.Equal(50_040.00m, sellPx.Value);

        // Even with 0 bps offset, PostOnly price must remain strictly 1 tick non-crossing.
        Price tightBuy = FundingDispersionMath.ComputePassiveLimitPrice(btc, OrderSide.Buy, 50_000.00m, passiveOffsetBps: 0m);
        Price tightSell = FundingDispersionMath.ComputePassiveLimitPrice(btc, OrderSide.Sell, 50_000.00m, passiveOffsetBps: 0m);
        Assert.Equal(49_999.90m, tightBuy.Value);
        Assert.Equal(50_000.10m, tightSell.Value);
    }

    [Fact]
    public void Constructor_validates_config_invariants_execution_mode_and_duplicate_assets()
    {
        Assert.Throws<ArgumentException>(() => new FundingDispersionStrategy(BuildTestConfig() with
        {
            Assets = [new PerpAssetConfig { MarketKey = Key("BTCUSDT"), CandleSeries = Series("BTCUSDT") }],
        }));

        Assert.Throws<ArgumentException>(() => new FundingDispersionStrategy(BuildTestConfig() with
        {
            Assets =
            [
                new PerpAssetConfig { MarketKey = Key("BTCUSDT"), CandleSeries = Series("BTCUSDT") },
                new PerpAssetConfig { MarketKey = Key("BTCUSDT"), CandleSeries = Series("BTCUSDT") },
                new PerpAssetConfig { MarketKey = Key("ETHUSDT"), CandleSeries = Series("ETHUSDT") },
                new PerpAssetConfig { MarketKey = Key("SOLUSDT"), CandleSeries = Series("SOLUSDT") },
            ],
            LegsPerSide = 2,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingDispersionStrategy(BuildTestConfig() with
        {
            FastFundingEmaPeriods = 20,
            SlowFundingEmaPeriods = 10,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingDispersionStrategy(BuildTestConfig() with
        {
            RebalanceIntervalBars = 18,
            RebalancePhaseOffsetBars = 18,
        }));

        Assert.Throws<ArgumentException>(() => new FundingDispersionStrategy(BuildTestConfig() with
        {
            ExecutionMode = "invalidMode",
        }));
    }

    [Fact]
    public void Plugin_exposes_expected_id_and_version()
    {
        FundingDispersionPlugin plugin = new();
        Assert.Equal("newgodev.perp-funding-dispersion-carry", plugin.Id);
        Assert.Equal("1.0.0", plugin.Version);
    }

    [Fact]
    public void Synthetic_8perp_funding_dispersion_backtest_collects_positive_net_funding_uses_maker_fills_and_is_deterministic()
    {
        BacktestResult run1 = RunSyntheticDispersionBacktest(BuildTestConfig(), out FundingDispersionStrategy strat1);
        BacktestResult run2 = RunSyntheticDispersionBacktest(BuildTestConfig(), out FundingDispersionStrategy strat2);

        Assert.Empty(run1.FaultedStrategies);
        Assert.Empty(run1.Liquidations);
        Assert.Equal(0, strat1.RejectedOrderCount);
        Assert.True(strat1.TotalFundingUpdatesObserved >= 300);
        Assert.True(run1.TotalOrders >= 8);
        Assert.True(strat1.MakerFillCount > 0, $"Expected passive PostOnly maker fills > 0, observed {strat1.MakerFillCount}");
        Assert.Contains(run1.Fills, f => f.LiquiditySide == LiquiditySide.Maker);
        Assert.Contains(run1.Positions, p => p.EntrySide == PositionSide.Long);
        Assert.Contains(run1.Positions, p => p.EntrySide == PositionSide.Short);

        decimal netFunding = run1.Funding.Sum(f => f.Amount);
        Assert.True(netFunding > 0m, $"Expected strictly positive net funding carry, observed {netFunding}");
        Assert.True(run1.Currencies[0].TotalPnl > 0m, $"Expected positive total PnL from carry dispersion, observed {run1.Currencies[0].TotalPnl}");

        // Exact bit-for-bit determinism across repeated runs.
        Assert.Equal(run1.TotalOrders, run2.TotalOrders);
        Assert.Equal(run1.TotalPositions, run2.TotalPositions);
        Assert.Equal(run1.Funding.Count, run2.Funding.Count);
        Assert.Equal(run1.Currencies[0].EndingBalance, run2.Currencies[0].EndingBalance);
        Assert.Equal(run1.Currencies[0].TotalPnl, run2.Currencies[0].TotalPnl);
        Assert.Equal(strat1.MakerFillCount, strat2.MakerFillCount);
        Assert.Equal(strat1.TakerFillCount, strat2.TakerFillCount);
        Assert.Equal(strat1.HighWaterMark, strat2.HighWaterMark);
        Assert.Equal(strat1.FastFundingEmaOf(Key("BTCUSDT")), strat2.FastFundingEmaOf(Key("BTCUSDT")));
    }

    [Fact]
    public void Synthetic_backtest_is_invariant_to_intra_timestamp_bar_arrival_order()
    {
        BacktestResult normal = RunSyntheticDispersionBacktest(BuildTestConfig(), out FundingDispersionStrategy s1, reverseIntraTimestampOrder: false);
        BacktestResult reversed = RunSyntheticDispersionBacktest(BuildTestConfig(), out FundingDispersionStrategy s2, reverseIntraTimestampOrder: true);

        Assert.Empty(normal.FaultedStrategies);
        Assert.Empty(reversed.FaultedStrategies);
        Assert.Equal(normal.TotalOrders, reversed.TotalOrders);
        Assert.Equal(normal.TotalPositions, reversed.TotalPositions);
        Assert.Equal(normal.Currencies[0].EndingBalance, reversed.Currencies[0].EndingBalance);
        Assert.Equal(normal.Currencies[0].TotalPnl, reversed.Currencies[0].TotalPnl);
        Assert.Equal(s1.MakerFillCount, s2.MakerFillCount);
        Assert.Equal(s1.TakerFillCount, s2.TakerFillCount);
        Assert.Equal(s1.BarStepsElapsed, s2.BarStepsElapsed);
    }

    [Fact]
    public void Synthetic_passive_limit_mode_earns_maker_fills_and_lowers_commissions_vs_market_taker()
    {
        FundingDispersionConfig passiveCfg = BuildTestConfig() with { ExecutionMode = ExecutionModes.PassiveLimitWithFallback, PassiveOffsetBps = 8m };
        FundingDispersionConfig takerCfg = BuildTestConfig() with { ExecutionMode = ExecutionModes.MarketTaker };

        BacktestResult passiveRun = RunSyntheticDispersionBacktest(passiveCfg, out FundingDispersionStrategy passiveStrat);
        BacktestResult takerRun = RunSyntheticDispersionBacktest(takerCfg, out FundingDispersionStrategy takerStrat);

        Assert.Empty(passiveRun.FaultedStrategies);
        Assert.Empty(takerRun.FaultedStrategies);
        Assert.True(passiveStrat.MakerFillCount > 0);
        Assert.Equal(0, takerStrat.MakerFillCount);
        Assert.True(takerStrat.TakerFillCount > 0);
        Assert.True(passiveRun.Currencies[0].TotalCommissions < takerRun.Currencies[0].TotalCommissions,
            $"Expected passive PostOnly commissions ({passiveRun.Currencies[0].TotalCommissions}) < market taker commissions ({takerRun.Currencies[0].TotalCommissions}).");
    }

    [Fact]
    public void Synthetic_zero_funding_ablation_stays_completely_flat_with_zero_orders()
    {
        FundingDispersionConfig cfg = BuildTestConfig() with { UseFundingSignal = false };
        BacktestResult run = RunSyntheticDispersionBacktest(cfg, out FundingDispersionStrategy strat);

        Assert.Empty(run.FaultedStrategies);
        Assert.Equal(0, run.TotalOrders);
        Assert.Equal(0, run.TotalPositions);
        Assert.Equal(100_000m, run.Currencies[0].EndingBalance);
        Assert.True(strat.CashHoldRebalanceCount > 0);
    }

    [Fact]
    public void Synthetic_wick_climax_veto_and_cash_hold_gate_trigger_cleanly_in_engine()
    {
        BacktestResult run = RunSyntheticDispersionBacktest(
            BuildTestConfig() with { MinFundingSpread8h = 0.00015m },
            out FundingDispersionStrategy strat,
            injectCompressedRegimeAndClimaxWicks: true);

        Assert.Empty(run.FaultedStrategies);
        Assert.Empty(run.Liquidations);
        Assert.True(strat.WickVetoTriggeredCount > 0, "Expected 4h climax wick veto to trigger on injected extreme candles.");
        Assert.True(strat.CashHoldRebalanceCount > 0, "Expected dispersion fee-hurdle cash-hold gate to fire during compressed funding regime.");
    }

    [Fact]
    public void Synthetic_checkpoint_OnSave_OnLoad_and_OnReset_roundtrip_all_state_fields()
    {
        _ = RunSyntheticDispersionBacktest(BuildTestConfig(), out FundingDispersionStrategy source, injectCompressedRegimeAndClimaxWicks: true);
        IDictionary<string, byte[]> saved = ((IStatefulAccessor)new Accessor(source)).Save();

        FundingDispersionStrategy restored = new(BuildTestConfig());
        ((IStatefulAccessor)new Accessor(restored)).Load(saved);

        Assert.Equal(source.HighWaterMark, restored.HighWaterMark);
        Assert.Equal(source.DrawdownBrakeLatched, restored.DrawdownBrakeLatched);
        Assert.Equal(source.BarStepsElapsed, restored.BarStepsElapsed);
        Assert.Equal(source.RebalanceStepIndex, restored.RebalanceStepIndex);
        Assert.Equal(source.MakerFillCount, restored.MakerFillCount);
        Assert.Equal(source.TakerFillCount, restored.TakerFillCount);
        Assert.Equal(source.WickVetoTriggeredCount, restored.WickVetoTriggeredCount);
        Assert.Equal(source.CashHoldRebalanceCount, restored.CashHoldRebalanceCount);
        Assert.Equal(source.TotalFundingUpdatesObserved, restored.TotalFundingUpdatesObserved);
        Assert.Equal(source.FastFundingEmaOf(Key("BTCUSDT")), restored.FastFundingEmaOf(Key("BTCUSDT")));
        Assert.Equal(source.SlowFundingEmaOf(Key("LINKUSDT")), restored.SlowFundingEmaOf(Key("LINKUSDT")));
        Assert.Equal(source.CloseHistoryCountOf(Key("ETHUSDT")), restored.CloseHistoryCountOf(Key("ETHUSDT")));

        typeof(FundingDispersionStrategy)
            .GetMethod("OnReset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(restored, null);

        Assert.Equal(0m, restored.HighWaterMark);
        Assert.Equal(0, restored.BarStepsElapsed);
        Assert.Equal(0, restored.MakerFillCount);
        Assert.Equal(0, restored.TotalFundingUpdatesObserved);
        Assert.Null(restored.FastFundingEmaOf(Key("BTCUSDT")));
        Assert.Equal(0, restored.CloseHistoryCountOf(Key("ETHUSDT")));
    }

    private interface IStatefulAccessor
    {
        IDictionary<string, byte[]> Save();
        void Load(IDictionary<string, byte[]> state);
    }

    private sealed class Accessor(FundingDispersionStrategy s) : IStatefulAccessor
    {
        public IDictionary<string, byte[]> Save() =>
            (IDictionary<string, byte[]>)typeof(FundingDispersionStrategy)
                .GetMethod("OnSave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, null)!;

        public void Load(IDictionary<string, byte[]> state) =>
            typeof(FundingDispersionStrategy)
                .GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, [state]);
    }

    private static FundingDispersionConfig BuildTestConfig() => new()
    {
        StrategyId = new StrategyId("FundingDispersionTest-001"),
        Venue = Binance,
        Assets = TestSymbols.Select(s => new PerpAssetConfig { MarketKey = Key(s), CandleSeries = Series(s) }).ToArray(),
        FastFundingEmaPeriods = 4,
        SlowFundingEmaPeriods = 8,
        FastFundingWeight = 0.60m,
        MinFundingSamples = 4,
        VolWindowBars = 12,
        AtrPeriod = 8,
        LegsPerSide = 2,
        MinActiveLegsPerSide = 2,
        MinFundingSpread8h = 0.00010m,
        CarryHysteresis8h = 0.00002m,
        TargetGrossExposure = 1.40m,
        MaxSingleAssetWeight = 0.45m,
        RebalanceIntervalBars = 12,
        RebalanceDeadband = 0.03m,
        ExecutionMode = ExecutionModes.PassiveLimitWithFallback,
        PassiveOffsetBps = 8m,
    };

    private static BacktestResult RunSyntheticDispersionBacktest(
        FundingDispersionConfig cfg,
        out FundingDispersionStrategy strategy,
        bool reverseIntraTimestampOrder = false,
        bool injectCompressedRegimeAndClimaxWicks = false)
    {
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-funding-dispersion-8perp" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });

        CryptoPerpetual[] instruments = TestSymbols.Select(s => MakePerp(s)).ToArray();
        foreach (CryptoPerpetual inst in instruments)
        {
            engine.AddInstrument(inst);
        }

        decimal[] prices = [40_000m, 2_500m, 120m, 350m, 0.60m, 0.50m, 0.12m, 16m];
        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        for (int barIdx = 1; barIdx <= 120; barIdx++)
        {
            UnixNanos ts = new(startNs + (barIdx * fourHoursNs));
            decimal[] nextPrices = new decimal[TestSymbols.Length];
            for (int k = 0; k < TestSymbols.Length; k++)
            {
                // Bounded mean-reverting oscillation so price PnL is near zero and funding carry dominates cleanly.
                decimal wave = ((barIdx + k) % 4) switch
                {
                    0 => 0.004m,
                    1 => -0.004m,
                    2 => 0.003m,
                    _ => -0.003m,
                };
                nextPrices[k] = prices[k] * (1m + wave);
            }

            IEnumerable<int> indices = reverseIntraTimestampOrder
                ? Enumerable.Range(0, TestSymbols.Length).Reverse()
                : Enumerable.Range(0, TestSymbols.Length);

            foreach (int k in indices)
            {
                decimal o = prices[k];
                decimal c = nextPrices[k];
                decimal h = Math.Max(o, c) * 1.006m;
                decimal l = Math.Min(o, c) * 0.994m;

                if (injectCompressedRegimeAndClimaxWicks && barIdx == 35 && k == 7)
                {
                    // Massive capitulation flush wick (> 4x normal ATR) on LINKUSDT.
                    h = Math.Max(o, c) * 1.005m;
                    l = Math.Min(o, c) * 0.920m;
                }

                data.Add(new Bar(
                    Series(TestSymbols[k]),
                    instruments[k].MakePrice(o),
                    instruments[k].MakePrice(h),
                    instruments[k].MakePrice(l),
                    instruments[k].MakePrice(c),
                    instruments[k].MakeQuantity(500m),
                    ts,
                    ts));
            }

            // Real 8-hour funding settlements (every 2nd 4h bar).
            if (barIdx % 2 == 0)
            {
                bool compressedPhase = injectCompressedRegimeAndClimaxWicks && barIdx >= 60 && barIdx <= 84;
                bool flipRegime = barIdx > 84;

                for (int k = 0; k < TestSymbols.Length; k++)
                {
                    decimal rate;
                    if (compressedPhase)
                    {
                        rate = 0.00010m;
                    }
                    else if (!flipRegime)
                    {
                        rate = k switch
                        {
                            0 or 1 => -0.00045m,
                            6 or 7 => 0.00075m,
                            _ => 0.00010m,
                        };
                    }
                    else
                    {
                        rate = k switch
                        {
                            6 or 7 => -0.00040m,
                            0 or 1 => 0.00070m,
                            _ => 0.00010m,
                        };
                    }

                    data.Add(new FundingRateUpdate(Key(TestSymbols[k]), rate, null, ts, ts));
                }
            }

            prices = nextPrices;
        }

        engine.AddData(data);
        strategy = new FundingDispersionStrategy(cfg);
        engine.AddStrategy(strategy);
        engine.Run();
        return engine.GetResult();
    }
}
