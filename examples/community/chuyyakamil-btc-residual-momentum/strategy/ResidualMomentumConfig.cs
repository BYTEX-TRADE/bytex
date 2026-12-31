using Bytex.Core.Model.Data;
using Bytex.Core.Trading;

namespace Chuyyakamil.ResidualMomentum;

public sealed record ResidualMomentumConfig : StrategyConfig
{
    /// <summary>The series every coin is regressed on and hedged with.</summary>
    public required CandleSeries Btc { get; init; }

    public required IReadOnlyList<CandleSeries> Coins { get; init; }

    public int LookbackDays { get; init; } = 90;

    /// <summary>Absolute t-statistic that opens a position.</summary>
    public decimal EntryT { get; init; } = 1.0m;

    /// <summary>No new positions while the average R squared is above this. 1 switches the gate off.</summary>
    public decimal MaxMeanRSquared { get; init; } = 0.60m;

    /// <summary>Yearly volatility aimed for if every coin holds a position and residuals are independent.</summary>
    public decimal TargetVol { get; init; } = 0.15m;

    public decimal MaxCoinWeight { get; init; } = 0.10m;

    /// <summary>Limit on coins plus BTC hedge, as a multiple of equity.</summary>
    public decimal MaxGross { get; init; } = 2m;

    public decimal StopSigmas { get; init; } = 4m;

    public decimal MaxDrawdown { get; init; } = 0.15m;

    public int PauseDays { get; init; } = 14;

    /// <summary>A held coin is resized only when it is off target by this share of the target.</summary>
    public decimal RebalanceBand { get; init; } = 0.30m;

    /// <summary>The BTC hedge is resized only when it is off by this share of equity.</summary>
    public decimal HedgeBand { get; init; } = 0.05m;

    /// <summary>False runs the control: raw momentum, no hedge.</summary>
    public bool RemoveBtc { get; init; } = true;

    /// <summary>
    /// Bar backtests fill at the next bar's open. False sends plain market orders, which a live venue needs and
    /// which the simulator prices from the bar that has just closed.
    /// </summary>
    public bool FillAtNextOpen { get; init; } = true;

    /// <summary>How long to wait after a bar closes for the other series to deliver theirs.</summary>
    public int SettleSeconds { get; init; } = 5;
}
