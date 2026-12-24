using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Sireadell.OverdueTrade;

/// <summary>What closes a trade that has reached neither its stop nor its target.</summary>
public enum ExitClock
{
    /// <summary>The submitted rule: the trade is overdue once it has used its budget of squared price movement.</summary>
    Movement,

    /// <summary>Control B: an ordinary time stop, <see cref="OverdueTradeConfig.MaxBars"/> candles after the fill.</summary>
    Bars,

    /// <summary>Control A: nothing. The trade waits for its stop or its target.</summary>
    None,
}

public sealed record OverdueTradeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Distance from the entry price down to the stop, as a share of the entry price.</summary>
    public decimal StopFraction { get; init; } = 0.08m;

    /// <summary>Distance from the entry price up to the target, as a share of the entry price.</summary>
    public decimal TargetFraction { get; init; } = 0.16m;

    /// <summary>How many expected budgets of movement a trade may use before it is overdue.</summary>
    public decimal OverdueFactor { get; init; } = 1m;

    /// <summary>The share of equity lost if the stop fills at its own price, before fees.</summary>
    public decimal RiskFraction { get; init; } = 0.02m;

    /// <summary>The most a position may cost as a share of equity. The account is a cash account: no leverage.</summary>
    public decimal MaxExposure { get; init; } = 0.25m;

    public ExitClock ExitClock { get; init; } = ExitClock.Movement;

    /// <summary>Candles a trade may stay open. Read only by <see cref="ExitClock.Bars"/>.</summary>
    public int MaxBars { get; init; } = 240;
}
