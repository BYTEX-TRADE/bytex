using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Kangmochi.PathGuardedBracket;

/// <summary>
/// Configuration for <see cref="PathGuardedBracketStrategy"/>.
/// All parameters are decimal/integer values with explicit validation and frozen defaults.
/// </summary>
public sealed record PathGuardedBracketConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Macro trend filter EMA period (closed bars).</summary>
    public int TrendEmaPeriod { get; init; } = 200;

    /// <summary>Short-term ATR period used for volatility compression and bracket distances.</summary>
    public int FastAtrPeriod { get; init; } = 14;

    /// <summary>Long-term ATR baseline period for compression detection.</summary>
    public int SlowAtrPeriod { get; init; } = 50;

    /// <summary>Maximum ATR(fast)/ATR(slow) ratio required to qualify as compressed volatility.</summary>
    public decimal CompressionRatioMax { get; init; } = 0.90m;

    /// <summary>Number of prior closed bars defining the breakout high level.</summary>
    public int BreakoutLookback { get; init; } = 12;

    /// <summary>Lookback window for causal single-bar range and volume distributions.</summary>
    public int ContextWindow { get; init; } = 24;

    /// <summary>Entry stop-limit trigger buffer above the breakout high, in multiples of fast ATR.</summary>
    public decimal EntryBufferAtr { get; init; } = 0.10m;

    /// <summary>Slippage cap above the stop trigger for the StopLimit entry, in multiples of fast ATR.</summary>
    public decimal EntryLimitCapAtr { get; init; } = 0.35m;

    /// <summary>Stop-loss distance below entry trigger, in multiples of fast ATR.</summary>
    public decimal StopAtrMultiple { get; init; } = 1.15m;

    /// <summary>Take-profit distance above entry trigger, in multiples of fast ATR.</summary>
    public decimal TargetAtrMultiple { get; init; } = 1.90m;

    /// <summary>Fraction of current equity risked per trade measured from worst-case entry (<c>limitCap</c>) to stop-loss.</summary>
    public decimal RiskPerTradeFraction { get; init; } = 0.01m;

    /// <summary>Maximum fraction of current equity allocated to notional spot exposure.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.35m;

    /// <summary>Cancel an unfilled resting bracket after this many closed bars.</summary>
    public int EntryExpiryBars { get; init; } = 6;

    /// <summary>Force-close any open position after this many closed bars.</summary>
    public int MaxHoldBars { get; init; } = 48;

    /// <summary>Halt new entries once peak-to-trough equity drawdown exceeds this fraction.</summary>
    public decimal MaxDrawdownFraction { get; init; } = 0.15m;

    /// <summary>
    /// Enables the causal intrabar range-ambiguity gate (Guard 1).
    /// Independently toggleable from <see cref="EnableVolumeBudgetCap"/> for 2x2 ablation.
    /// </summary>
    public bool EnableRangeFragilityGate { get; init; } = true;

    /// <summary>
    /// Enables the causal single-bar volume budget cap (Guard 2).
    /// Independently toggleable from <see cref="EnableRangeFragilityGate"/> for 2x2 ablation.
    /// </summary>
    public bool EnableVolumeBudgetCap { get; init; } = true;

    /// <summary>
    /// Minimum ratio of planned bracket span (TP - SL) to the maximum realized single-bar range
    /// over the last <see cref="ContextWindow"/> closed bars.
    /// </summary>
    public decimal MinBracketToRecentMaxRange { get; init; } = 1.25m;

    /// <summary>
    /// Minimum ratio of the shorter bracket leg min(TP - Entry, Entry - SL) to the median realized
    /// single-bar range over the last <see cref="ContextWindow"/> closed bars.
    /// </summary>
    public decimal MinLegToMedianRange { get; init; } = 1.50m;

    /// <summary>
    /// Causal upper bound on order quantity as a share of rolling median bar volume.
    /// Kept below half of BYTEX's default 0.10 BarVolumeShare so entry and exit can share one bar cleanly.
    /// </summary>
    public decimal MaxBarVolumeFraction { get; init; } = 0.04m;

    /// <summary>
    /// Optional fixed quantity override for deterministic synthetic unit tests only.
    /// Leave null for production/backtest risk-based sizing.
    /// </summary>
    public decimal? FixedQuantityOverride { get; init; }
}
