using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Sireadell.BaselTrafficLight;

/// <summary>How the strategy decides what share of the account to hold.</summary>
public enum HoldingRule
{
    /// <summary>The submitted rule: the multiplier comes from how often the forecast has been wrong.</summary>
    Graded,

    /// <summary>
    /// Control: everything the same, except that a complete record is ignored and the multiplier is
    /// <see cref="BaselTrafficLightConfig.FixedMultiplier"/>. The difference from <see cref="Graded"/> is the exception count.
    /// </summary>
    Ungraded,

    /// <summary>Control: ordinary volatility targeting, with the same start, band, stop and cool-off.</summary>
    Volatility,

    /// <summary>Control: always hold <see cref="BaselTrafficLightConfig.Weight"/> of equity, same start and band, no stop.</summary>
    ConstantMix,

    /// <summary>Control: buy <see cref="BaselTrafficLightConfig.MaxExposure"/> of equity once, same start, never trade again.</summary>
    BuyAndHold,
}

public sealed record BaselTrafficLightConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public HoldingRule Rule { get; init; } = HoldingRule.Graded;

    /// <summary>How many daily losses the forecast is read from.</summary>
    public int VarWindow { get; init; } = 250;

    /// <summary>The share of days allowed to be worse than the forecast: 0.01 is a 99 % one-day value at risk.</summary>
    public decimal Coverage { get; init; } = 0.01m;

    /// <summary>How many daily forecasts are averaged. The volatility control measures over the same number of days.</summary>
    public int AverageDays { get; init; } = 60;

    /// <summary>The most the coin may be as a share of equity. The account is a cash account: no borrowing.</summary>
    public decimal MaxExposure { get; init; } = 0.95m;

    /// <summary>Trade only when the holding is this share of equity away from its target, so fees stay small.</summary>
    public decimal RebalanceBand { get; init; } = 0.05m;

    /// <summary>How many further daily closes must pass after a stop before the coin may be bought again.</summary>
    public int CoolOffDays { get; init; } = 10;

    /// <summary>Used by <see cref="HoldingRule.Ungraded"/> only.</summary>
    public decimal FixedMultiplier { get; init; } = 3m;

    /// <summary>Used by <see cref="HoldingRule.Volatility"/> only: the daily standard deviation the account aims for.</summary>
    public decimal VolatilityTarget { get; init; } = 0.02m;

    /// <summary>Used by <see cref="HoldingRule.ConstantMix"/> only.</summary>
    public decimal Weight { get; init; } = 0.40m;
}
