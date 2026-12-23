using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace ZoeLeaf.EfficiencyRegime;

/// <summary>
/// Configuration for <see cref="EfficiencyRegimeStrategy"/>.
/// All price, quantity, and risk parameters use exact fixed-point <see cref="decimal"/> values.
/// </summary>
public sealed record EfficiencyRegimeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int EfficiencyPeriod { get; init; } = 12;

    public int FastHmaPeriod { get; init; } = 14;

    public int SlowHmaPeriod { get; init; } = 34;

    public int AtrPeriod { get; init; } = 14;

    public int BollingerPeriod { get; init; } = 20;

    public decimal BollingerStdDev { get; init; } = 2.0m;

    public int RsiPeriod { get; init; } = 14;

    /// <summary>Minimum Kaufman Efficiency Ratio required to classify the bar as a directional trend regime.</summary>
    public decimal TrendEfficiencyThreshold { get; init; } = 0.42m;

    /// <summary>Maximum Kaufman Efficiency Ratio allowed to classify the bar as a range-bound mean-reversion regime.</summary>
    public decimal RangeEfficiencyThreshold { get; init; } = 0.20m;

    /// <summary>Minimum ATR as a fraction of close price required to trade, filtering out dead/flat tape.</summary>
    public decimal MinAtrFraction { get; init; } = 0.0005m;

    /// <summary>
    /// Minimum ratio of planned initial stop/target distance to round-trip instrument fees (<c>TakerFee + MakerFee</c>).
    /// Prevents taking trades whose expected price excursion cannot cover execution costs.
    /// </summary>
    public decimal MinRewardToFeeMultiple { get; init; } = 3.0m;

    public decimal TrendRsiMin { get; init; } = 52m;

    public decimal TrendRsiMax { get; init; } = 74m;

    public decimal RangeRsiMax { get; init; } = 38m;

    public decimal TrendStopAtrMultiple { get; init; } = 2.4m;

    public decimal TrendPartialTargetR { get; init; } = 1.4m;

    public decimal TrendTrailAtrMultiple { get; init; } = 2.0m;

    public int TrendMinHoldBars { get; init; } = 4;

    public decimal RangeStopAtrMultiple { get; init; } = 1.8m;

    public decimal RangePartialTargetR { get; init; } = 1.0m;

    public decimal RangeMinRewardAtrMultiple { get; init; } = 1.2m;

    public int RangeMaxHoldBars { get; init; } = 45;

    /// <summary>Fraction of the initial entry quantity closed at the first scale-out limit target.</summary>
    public decimal PartialTakeProfitFraction { get; init; } = 0.50m;

    /// <summary>Buffer above average entry price when moving the protective stop to breakeven (covers taker+maker fees).</summary>
    public decimal BreakevenBufferFraction { get; init; } = 0.0025m;

    /// <summary>Fraction of free quote balance risked to the initial stop distance.</summary>
    public decimal RiskPerTradeFraction { get; init; } = 0.005m;

    /// <summary>Hard ceiling on single-trade notional as a fraction of free quote balance.</summary>
    public decimal MaxQuoteFraction { get; init; } = 0.20m;

    /// <summary>Hard ceiling on base order quantity to avoid outsized participation on single bars.</summary>
    public decimal MaxOrderQuantity { get; init; } = 0.50m;

    /// <summary>Number of closed bars to wait after a losing trade before re-entering.</summary>
    public int LossCooldownBars { get; init; } = 8;

    /// <summary>Minimum bars between any two closed positions to prevent rapid re-entry churn.</summary>
    public int BaseCooldownBars { get; init; } = 2;
}
