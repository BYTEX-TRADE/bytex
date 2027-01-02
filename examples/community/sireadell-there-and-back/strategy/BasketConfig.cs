using Bytex.Core.Trading;

namespace Sireadell.ThereAndBack;

/// <summary>When the account goes back to its shares.</summary>
public enum Trigger
{
    /// <summary>When the harvest since the last time, less the cost of trading, has reached <see cref="BasketConfig.MinHarvest"/>. The rule.</summary>
    Harvest,

    /// <summary>Every <see cref="BasketConfig.EveryDays"/> days. A control.</summary>
    Calendar,

    /// <summary>Buy once and never touch it again. A control.</summary>
    Never,
}

public sealed record BasketConfig : StrategyConfig
{
    public string Venue { get; init; } = "BINANCE";

    /// <summary>Coins by their code. Each needs daily candles of <c>CODEUSDT</c> on the venue. The list never changes.</summary>
    public required IReadOnlyList<string> Coins { get; init; }

    public Split Split { get; init; } = Split.SquareRoot;

    public Trigger Trigger { get; init; } = Trigger.Harvest;

    /// <summary>What one rebalance must bank, after its own cost: 0.01 is one percent of the account.</summary>
    public decimal MinHarvest { get; init; } = 0.01m;

    /// <summary>For <see cref="Trigger.Calendar"/> only.</summary>
    public int EveryDays { get; init; } = 30;

    /// <summary>Cost of one fill as a share of its value, fee and slippage together. Must be what the run charges.</summary>
    public decimal Cost { get; init; } = 0.0015m;

    /// <summary>Smaller orders are not sent, in USDT. Exchanges refuse them.</summary>
    public decimal MinOrder { get; init; } = 10m;
}
