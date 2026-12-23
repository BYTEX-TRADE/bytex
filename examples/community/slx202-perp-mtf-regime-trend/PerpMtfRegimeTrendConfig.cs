// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using Bytex.Core.Trading;

namespace Slx202.PerpMtf;

/// <summary>Lengths count completed bars of the respective series. Fractions are in units of one.</summary>
public sealed record PerpMtfRegimeTrendConfig : StrategyConfig
{
    public int FastEma { get; init; } = 20;
    public int SlowEma { get; init; } = 50;
    public decimal MinAdx { get; init; } = 20m;
    public int BreakoutHours { get; init; } = 20;
    public decimal RsiCeiling { get; init; } = 75m;
    public int CooldownHours { get; init; } = 12;

    public decimal RiskFraction { get; init; } = 0.005m;
    public decimal MaxNotionalLeverage { get; init; } = 1m;
    public decimal InitialStopAtr { get; init; } = 2m;
    public decimal TakeProfitR { get; init; } = 1.8m;
    public decimal ScaleOutFraction { get; init; } = 0.4m;
    public decimal TrailAtr { get; init; } = 3m;

    internal void Validate()
    {
        if (FastEma < 1 || SlowEma <= FastEma || BreakoutHours < 1 || CooldownHours < 0)
        {
            throw new ArgumentException("Use 0 < fast EMA < slow EMA, a positive breakout window and a nonnegative cooldown.");
        }

        if (MinAdx is < 0m or > 100m || RsiCeiling is <= 50m or > 100m)
        {
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture,
                $"ADX threshold {MinAdx} must be in [0, 100] and RSI ceiling {RsiCeiling} in (50, 100]."));
        }

        if (RiskFraction is <= 0m or >= 1m || ScaleOutFraction is <= 0m or >= 1m ||
            MaxNotionalLeverage <= 0m || InitialStopAtr <= 0m || TakeProfitR <= 0m || TrailAtr <= 0m)
        {
            throw new ArgumentException("Risk and scale-out fractions must be in (0, 1). Leverage and stop/target multiples must be positive.");
        }
    }
}
