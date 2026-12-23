using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Kangmochi.PathGuardedBracket;

/// <summary>
/// Configuration for <see cref="PathGuardedBracketStrategy"/>.
/// All parameters are decimal/integer values with explicit validation and frozen defaults
/// calibrated strictly on the SOLUSDT Development split (2022-2024) for an active 1h cadence
/// (~450-750 trades per asset over 5 years) with constant worst-case dollar risk per trade.
/// </summary>
public sealed record PathGuardedBracketConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Macro trend filter EMA period (closed 1h bars).</summary>
    public int TrendEmaPeriod { get; init; } = 200;

    /// <summary>Short-term ATR period used for volatility regime and baseline bracket distances.</summary>
    public int FastAtrPeriod { get; init; } = 14;

    /// <summary>Baseline ATR period for blowoff-spike regime rejection.</summary>
    public int SlowAtrPeriod { get; init; } = 50;

    /// <summary>Maximum ATR(fast)/ATR(slow) ratio required to avoid extreme blowoff-spike regimes.</summary>
    public decimal CompressionRatioMax { get; init; } = 1.35m;

    /// <summary>Number of prior closed bars defining the 12-hour breakout high level.</summary>
    public int BreakoutLookback { get; init; } = 12;

    /// <summary>Lookback window (closed bars) for causal median single-bar range and volume distributions.</summary>
    public int ContextWindow { get; init; } = 24;

    /// <summary>
    /// Short causal lookback window (closed bars) for active volatility-shock detection.
    /// Captures active ARCH volatility clustering without locking out entries for 24h after a stale spike.
    /// </summary>
    public int RecentShockWindow { get; init; } = 8;

    /// <summary>Entry stop-limit trigger buffer above the breakout high, in multiples of fast ATR.</summary>
    public decimal EntryBufferAtr { get; init; } = 0.00m;

    /// <summary>Slippage cap above the stop trigger for the StopLimit entry, in multiples of fast ATR.</summary>
    public decimal EntryLimitCapAtr { get; init; } = 0.35m;

    /// <summary>Baseline stop-loss distance below entry trigger, in multiples of fast ATR.</summary>
    public decimal StopAtrMultiple { get; init; } = 1.80m;

    /// <summary>Baseline take-profit distance above entry trigger, in multiples of fast ATR.</summary>
    public decimal TargetAtrMultiple { get; init; } = 5.00m;

    /// <summary>Fraction of current equity risked per trade measured from worst-case entry (<c>limitCap</c>) to stop-loss.</summary>
    public decimal RiskPerTradeFraction { get; init; } = 0.005m;

    /// <summary>Maximum fraction of current equity allocated to notional spot exposure.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.35m;

    /// <summary>Cancel an unfilled resting bracket after this many closed bars.</summary>
    public int EntryExpiryBars { get; init; } = 6;

    /// <summary>Force-close any open position after this many closed bars (4-day trend hold).</summary>
    public int MaxHoldBars { get; init; } = 96;

    /// <summary>Halt new entries once peak-to-trough equity drawdown exceeds this fraction.</summary>
    public decimal MaxDrawdownFraction { get; init; } = 0.25m;

    /// <summary>
    /// Enables Guard 1 (Causal Adaptive Range-Floor Intrabar Fragility Guard).
    /// Independently toggleable from <see cref="EnableVolumeBudgetCap"/> for 2x2 ablation.
    /// </summary>
    public bool EnableRangeFragilityGate { get; init; } = true;

    /// <summary>
    /// Enables Guard 2 (Causal Single-Bar Volume Budget Cap).
    /// Independently toggleable from <see cref="EnableRangeFragilityGate"/> for 2x2 ablation.
    /// </summary>
    public bool EnableVolumeBudgetCap { get; init; } = true;

    /// <summary>
    /// Minimum ratio of the stop-loss leg (EntryTrigger - SL) to the peak single-bar range over the last
    /// <see cref="RecentShockWindow"/> closed bars. When the baseline ATR stop is narrower than this causal
    /// floor, Guard 1 widens the bracket outside single-bar range noise while worst-case risk sizing scales
    /// quantity down to keep dollar risk per trade constant.
    /// </summary>
    public decimal MinStopToRecentShockRange { get; init; } = 1.25m;

    /// <summary>
    /// Minimum ratio of the stop-loss leg (EntryTrigger - SL) to the median single-bar range over the last
    /// <see cref="ContextWindow"/> closed bars.
    /// </summary>
    public decimal MinStopToMedianRange { get; init; } = 2.00m;

    /// <summary>
    /// Maximum allowable stop distance as a fraction of entry trigger after adaptive widening;
    /// extreme crash bars exceeding this cap are skipped cleanly.
    /// </summary>
    public decimal MaxGuardedStopFraction { get; init; } = 0.15m;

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
