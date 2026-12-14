using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace ZoeLeaf.MtfIchimokuBracket;

/// <summary>
/// Configuration for <see cref="MtfIchimokuBracketStrategy"/>.
/// All price, quantity, and risk parameters use exact fixed-point <see cref="decimal"/> values.
/// </summary>
public sealed record MtfIchimokuBracketConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Higher-timeframe bar duration in minutes aggregated deterministically from the subscribed bar stream.</summary>
    public int HtfMinutes { get; init; } = 15;

    public int IchimokuConversionPeriod { get; init; } = 9;

    public int IchimokuBasePeriod { get; init; } = 26;

    public int IchimokuSpanBPeriod { get; init; } = 52;

    public int IchimokuDisplacement { get; init; } = 26;

    public int HtfAtrPeriod { get; init; } = 14;

    public int StochKPeriod { get; init; } = 14;

    public int StochDPeriod { get; init; } = 3;

    /// <summary>Maximum prior-bar %K level considered an oversold pullback inside the HTF uptrend.</summary>
    public decimal StochOversold { get; init; } = 35m;

    /// <summary>Minimum initial stop distance expressed as a multiple of HTF ATR.</summary>
    public decimal MinStopHtfAtrMultiple { get; init; } = 1.2m;

    /// <summary>Maximum initial stop distance expressed as a multiple of HTF ATR.</summary>
    public decimal MaxStopHtfAtrMultiple { get; init; } = 2.8m;

    /// <summary>Reward-to-risk ratio used to place the bracket take-profit limit order.</summary>
    public decimal RewardToRisk { get; init; } = 2.0m;

    /// <summary>Minimum ratio of planned target distance to round-trip instrument fees (<c>TakerFee + MakerFee</c>).</summary>
    public decimal MinRewardToFeeMultiple { get; init; } = 3.0m;

    /// <summary>Fraction of free quote balance risked to the initial stop distance.</summary>
    public decimal RiskPerTradeFraction { get; init; } = 0.005m;

    /// <summary>Hard ceiling on single-trade notional as a fraction of free quote balance.</summary>
    public decimal MaxQuoteFraction { get; init; } = 0.25m;

    /// <summary>Hard ceiling on base order quantity so bracket entries and stops fit inside single-bar volume participation.</summary>
    public decimal MaxOrderQuantity { get; init; } = 0.095m;

    /// <summary>Closed LTF bars to wait after any closed position before re-entering.</summary>
    public int BaseCooldownBars { get; init; } = 15;

    /// <summary>Closed LTF bars to wait after a realized loss before re-entering.</summary>
    public int LossCooldownBars { get; init; } = 45;
}
