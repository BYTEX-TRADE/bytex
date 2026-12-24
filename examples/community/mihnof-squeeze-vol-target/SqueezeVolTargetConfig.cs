using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Mihnof.SqueezeVolTarget;

/// <summary>
/// Configuration for the volatility-targeted Bollinger/Keltner squeeze breakout strategy.
/// All parameters use standard textbook defaults and fixed-point decimals.
/// </summary>
public sealed record SqueezeVolTargetConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Lookback period for Bollinger Bands, Keltner Channel, and volume baseline.</summary>
    public int ChannelPeriod { get; init; } = 20;

    /// <summary>Bollinger Band standard-deviation width.</summary>
    public decimal BollingerWidth { get; init; } = 2.0m;

    /// <summary>Keltner Channel ATR multiplier.</summary>
    public decimal KeltnerMultiplier { get; init; } = 1.5m;

    /// <summary>Donchian breakout lookback (excluding current bar).</summary>
    public int BreakoutPeriod { get; init; } = 20;

    /// <summary>Trend-filter EMA period.</summary>
    public int TrendEmaPeriod { get; init; } = 50;

    /// <summary>ATR lookback for risk sizing and trailing stops.</summary>
    public int AtrPeriod { get; init; } = 14;

    /// <summary>Minimum consecutive bars with Bollinger Bands strictly inside Keltner Channel.</summary>
    public int MinSqueezeBars { get; init; } = 3;

    /// <summary>Maximum bars after squeeze release during which an upside breakout remains valid.</summary>
    public int ReleaseWindowBars { get; init; } = 6;

    /// <summary>Minimum bar volume relative to its rolling SMA to confirm expansion.</summary>
    public decimal VolumeMultiplier { get; init; } = 1.25m;

    /// <summary>Fraction of free quote balance risked to the initial ATR stop (e.g. 0.015 = 1.5%).</summary>
    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    /// <summary>Maximum fraction of free quote balance allocated to any single position (e.g. 0.50 = 50%).</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.50m;

    /// <summary>Initial protective stop distance in ATR multiples below entry close.</summary>
    public decimal InitialStopAtr { get; init; } = 2.0m;

    /// <summary>Chandelier trailing stop distance in ATR multiples below highest close since entry.</summary>
    public decimal TrailingStopAtr { get; init; } = 2.5m;

    /// <summary>Bars to hold a position before checking the stalled-trade time stop (&lt; +1R).</summary>
    public int MaxHoldBars { get; init; } = 48;

    /// <summary>Cooldown bars after an exit before another entry can trigger.</summary>
    public int CooldownBars { get; init; } = 6;
}
