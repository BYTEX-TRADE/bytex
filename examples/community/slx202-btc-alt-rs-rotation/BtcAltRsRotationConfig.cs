// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model.Data;
using Bytex.Core.Trading;

namespace Slx202.BtcAltRsRotation;

/// <summary>Periods count synchronized closes. ROC uses percentage points, risk and allocation use fractions.</summary>
public sealed record BtcAltRsRotationConfig : StrategyConfig
{
    public required CandleSeries Benchmark { get; init; }

    public required CandleSeries Asset { get; init; }

    public decimal PanicAtrFraction { get; init; } = 0.025m;

    public int AltTrendPeriod { get; init; } = 50;

    public decimal MinAdx { get; init; } = 22m;

    public int RsFastPeriod { get; init; } = 12;

    public int RsSlowPeriod { get; init; } = 48;

    public int RsRocPeriod { get; init; } = 18;

    public decimal MinRsRoc { get; init; } = 2m;

    public int CooldownBars { get; init; } = 12;

    public decimal RiskFraction { get; init; } = 0.015m;

    public decimal MaxAllocation { get; init; } = 0.60m;

    public decimal InitialStopAtr { get; init; } = 2.5m;

    public decimal TrailAtr { get; init; } = 3.5m;

    public decimal TightTrailAtr { get; init; } = 2m;

    internal void Validate()
    {
        if (Benchmark != CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider")
            || (Asset != CandleSeries.Parse("bx-candle:v2/BINANCE/LINKUSDT/hour/4/last/provider")
                && Asset != CandleSeries.Parse("bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider")))
        {
            throw new ArgumentException("Use BTCUSDT as benchmark and LINKUSDT or SOLUSDT as the asset on Binance spot 4h.");
        }

        if (AltTrendPeriod < 1 || RsFastPeriod < 1 || RsSlowPeriod <= RsFastPeriod || RsRocPeriod < 1
            || MinAdx is < 0m or > 100m || MinRsRoc < 0m || PanicAtrFraction <= 0m || CooldownBars < 0)
        {
            throw new ArgumentException("Invalid trend, relative strength, volatility or cooldown settings.");
        }

        if (RiskFraction is <= 0m or > 1m || MaxAllocation is <= 0m or > 1m
            || InitialStopAtr <= 0m || TightTrailAtr <= 0m || TrailAtr <= TightTrailAtr)
        {
            throw new ArgumentException("Invalid risk or allocation fraction, stop distance or trailing multipliers.");
        }
    }
}
