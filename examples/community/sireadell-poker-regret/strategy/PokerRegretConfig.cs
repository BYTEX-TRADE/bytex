using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Sireadell.PokerRegret;

/// <summary>What decides the share of equity in each coin. Everything else is the same in all five.</summary>
public enum HoldingRule
{
    /// <summary>The submitted rule: shares in proportion to regret, and a regret below zero is set back to zero.</summary>
    Regret,

    /// <summary>Control 1: the older rule, where a regret may go below zero and has to climb back.</summary>
    NoClip,

    /// <summary>Control 2: <see cref="PokerRegretConfig.MixBtc"/> and <see cref="PokerRegretConfig.MixEth"/> every day.</summary>
    ConstantMix,

    /// <summary>Control 3: half of <see cref="PokerRegretConfig.MaxInvested"/> in a coin that is above its close 90 days ago.</summary>
    Trend90,

    /// <summary>Control 4: half of <see cref="PokerRegretConfig.MaxInvested"/> in each coin, bought once.</summary>
    BuyAndHold,
}

public sealed record PokerRegretConfig : StrategyConfig
{
    public required MarketKey BtcMarket { get; init; }

    public required CandleSeries BtcCandles { get; init; }

    public required MarketKey EthMarket { get; init; }

    public required CandleSeries EthCandles { get; init; }

    public HoldingRule Rule { get; init; } = HoldingRule.Regret;

    /// <summary>The most that may be in coins, as a share of equity. The rest is always cash.</summary>
    public decimal MaxInvested { get; init; } = 0.60m;

    /// <summary>A gap between target and holding smaller than this share of equity is left alone, unless the target is nothing.</summary>
    public decimal RebalanceBand { get; init; } = 0.05m;

    /// <summary>Distance of each coin's stop under its last daily close.</summary>
    public decimal StopFraction { get; init; } = 0.15m;

    /// <summary>Daily closes, counted from the one that ends the day of the stop, at which a stopped coin is not bought.</summary>
    public int CoolOffDays { get; init; } = 3;

    /// <summary>Fall of equity from its highest daily close that empties the account.</summary>
    public decimal BrakeDrawdown { get; init; } = 0.25m;

    /// <summary>Days in cash after that.</summary>
    public int BrakeDays { get; init; } = 30;

    /// <summary>Share of equity in BTC. Read only by <see cref="HoldingRule.ConstantMix"/>.</summary>
    public decimal MixBtc { get; init; }

    /// <summary>Share of equity in ETH. Read only by <see cref="HoldingRule.ConstantMix"/>.</summary>
    public decimal MixEth { get; init; }
}
