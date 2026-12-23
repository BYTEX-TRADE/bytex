using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Sireadell.DrawdownFloor;

/// <summary>How the strategy decides what to hold.</summary>
public enum HoldingRule
{
    /// <summary>The submitted rule: hold <c>multiplier x (equity - floor)</c>, the floor a fixed share of the best equity of the window.</summary>
    Floor,

    /// <summary>Control: always hold <see cref="DrawdownFloorConfig.Weight"/> of equity, rebalanced at the same band.</summary>
    ConstantMix,

    /// <summary>Control: buy <see cref="DrawdownFloorConfig.Weight"/> of equity on the first bar and never trade again.</summary>
    BuyAndHold,
}

public sealed record DrawdownFloorConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public HoldingRule Rule { get; init; } = HoldingRule.Floor;

    /// <summary>How many times the cushion (equity above the floor) is held in the coin. 4 means a 25 % fall uses up the cushion.</summary>
    public decimal Multiplier { get; init; } = 4m;

    /// <summary>The floor as a share of the best equity of the window: 0.90 allows at most a 10 % drawdown from it.</summary>
    public decimal FloorFraction { get; init; } = 0.90m;

    /// <summary>How far back the best equity is remembered, in days of bar time. 0 remembers it for the whole run.</summary>
    public decimal PeakWindowDays { get; init; } = 30m;

    /// <summary>The most the coin may be as a share of equity. The account is a cash account: no leverage.</summary>
    public decimal MaxExposure { get; init; } = 0.95m;

    /// <summary>Trade only when the holding is this share of equity away from its target, so fees stay small.</summary>
    public decimal RebalanceBand { get; init; } = 0.02m;

    /// <summary>The share of equity the two control rules hold.</summary>
    public decimal Weight { get; init; } = 0.40m;

    /// <summary>Keep a resting stop at the price where equity would reach the floor, so the floor holds between bars too.</summary>
    public bool FloorStop { get; init; } = true;
}
