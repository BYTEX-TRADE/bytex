using Bytex.Core.Trading;

namespace RebalancePremium;

/// <summary>
/// The rungs of the ablation. Each one keeps everything the rung below it does and adds one rule, so the difference
/// between two neighbouring runs is the effect of that rule and of nothing else.
/// </summary>
public enum BasketLayer
{
    /// <summary>Equal weights on selection day, then no trade until the next selection.</summary>
    Drift,

    /// <summary>Back to equal weights whenever a coin leaves its band.</summary>
    Rebalance,

    /// <summary>Stop buying a coin that collapses against the basket.</summary>
    CollapseGuard,

    /// <summary>Weights inverse to volatility, capped per coin.</summary>
    InverseVolatility,

    /// <summary>Scale the whole basket to a target volatility, never above fully invested.</summary>
    VolatilityTarget,

    /// <summary>Halve the exposure in a drawdown while the market trend is down.</summary>
    DrawdownBrake,
}

/// <summary>How a decision becomes a trade.</summary>
public enum BasketExecution
{
    /// <summary>Fill at the open of the next candle.</summary>
    NextOpen,

    /// <summary>A plain market order, which the engine fills halfway to the extreme of the last candle. A stress test.</summary>
    Market,
}

/// <summary>The coins to hold from a date on, largest traded value first.</summary>
public sealed record UniversePeriod(DateOnly From, IReadOnlyList<string> Members);

public sealed record RebalancePremiumConfig : StrategyConfig
{
    public required string Venue { get; init; }

    public string QuoteCurrency { get; init; } = "USDT";

    public required IReadOnlyList<UniversePeriod> Universe { get; init; }

    /// <summary>Trading ends the venue announced beforehand; the coin is sold at the first decision on or after its date.</summary>
    public IReadOnlyDictionary<string, DateOnly> AnnouncedExits { get; init; } = new Dictionary<string, DateOnly>(StringComparer.Ordinal);

    public BasketLayer Layer { get; init; } = BasketLayer.DrawdownBrake;

    public BasketExecution Execution { get; init; } = BasketExecution.NextOpen;

    /// <summary>How many of the listed members to hold.</summary>
    public int BasketSize { get; init; } = 12;

    /// <summary>A coin may leave its target by this fraction of the target before the basket is rebalanced.</summary>
    public decimal Band { get; init; } = 0.25m;

    /// <summary>No order below this fraction of equity, except to leave a coin altogether.</summary>
    public decimal MinTrade { get; init; } = 0.01m;

    /// <summary>The fraction of equity that is never invested; it pays fees and the gap between decision and fill.</summary>
    public decimal CashBuffer { get; init; } = 0.01m;

    public int VolatilityDays { get; init; } = 60;

    public decimal MaxWeight { get; init; } = 0.20m;

    public decimal VolatilityTarget { get; init; } = 0.25m;

    public int GuardDays { get; init; } = 7;

    /// <summary>How far a coin may fall behind the median coin over <see cref="GuardDays"/>: 0.5 is half its relative value.</summary>
    public decimal GuardDrop { get; init; } = 0.5m;

    public decimal BrakeDrawdown { get; init; } = 0.20m;

    public decimal BrakeFactor { get; init; } = 0.5m;

    /// <summary>The coin whose long moving average says whether the market trend is down.</summary>
    public string TrendCoin { get; init; } = "BTCUSDT";

    public int TrendDays { get; init; } = 200;
}
