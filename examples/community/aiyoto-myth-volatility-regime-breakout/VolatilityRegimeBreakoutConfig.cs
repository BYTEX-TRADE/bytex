using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Bytex.Community.VolatilityRegimeBreakout;

/// <summary>
/// Configuration for <see cref="VolatilityRegimeBreakoutStrategy"/>.
/// All thresholds and fractions are fixed-point decimals.
/// </summary>
public sealed record VolatilityRegimeBreakoutConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Fast Yang-Zhang volatility lookback (bars).</summary>
    public int FastVolPeriod { get; init; } = 14;

    /// <summary>Slow Yang-Zhang baseline volatility lookback (bars).</summary>
    public int SlowVolPeriod { get; init; } = 48;

    /// <summary>Donchian breakout channel lookback (excluding the current bar).</summary>
    public int BreakoutPeriod { get; init; } = 20;

    /// <summary>Macro trend EMA lookback (bars).</summary>
    public int TrendEmaPeriod { get; init; } = 50;

    /// <summary>ADX directional conviction lookback (bars).</summary>
    public int AdxPeriod { get; init; } = 14;

    /// <summary>ATR lookback used for stop distance and trailing stop.</summary>
    public int AtrPeriod { get; init; } = 14;

    /// <summary>Minimum ADX required to confirm a trending breakout.</summary>
    public decimal MinAdx { get; init; } = 18m;

    /// <summary>Maximum fast/slow Yang-Zhang volatility ratio permitted on entry.</summary>
    public decimal MaxEntryVolRatio { get; init; } = 1.30m;

    /// <summary>Fast/slow Yang-Zhang ratio above which the market is classified as a volatility shock.</summary>
    public decimal ShockVolRatio { get; init; } = 1.75m;

    /// <summary>Maximum inter-bar JumpShare permitted on entry.</summary>
    public decimal MaxEntryJumpShare { get; init; } = 0.40m;

    /// <summary>Inter-bar JumpShare above which a jump-shock guard tightens/exits positions.</summary>
    public decimal ShockJumpShare { get; init; } = 0.65m;

    /// <summary>Initial protective stop distance in ATR multiples.</summary>
    public decimal StopAtrMultiplier { get; init; } = 2.0m;

    /// <summary>Chandelier trailing stop distance in ATR multiples once in profit.</summary>
    public decimal TrailAtrMultiplier { get; init; } = 2.2m;

    /// <summary>Tighter trailing stop distance applied during a JumpShock regime.</summary>
    public decimal ShockTrailAtrMultiplier { get; init; } = 1.0m;

    /// <summary>Fraction of free quote balance risked per trade based on initial stop distance.</summary>
    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    /// <summary>Maximum fraction of total equity committed to a single position.</summary>
    public decimal MaxPositionNotionalFraction { get; init; } = 0.45m;

    /// <summary>Target per-bar Yang-Zhang volatility used to scale position size down in elevated volatility.</summary>
    public decimal TargetBarVolatility { get; init; } = 0.010m;

    /// <summary>Bars to wait after a losing exit before permitting a new entry.</summary>
    public int CooldownBars { get; init; } = 6;

    /// <summary>Peak-to-trough equity drawdown fraction that pauses new entries.</summary>
    public decimal MaxDrawdownFraction { get; init; } = 0.15m;
}
