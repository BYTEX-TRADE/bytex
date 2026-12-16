// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Slx202.OrderbookImbalance;

public sealed record OrderbookImbalanceConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public decimal Size { get; init; } = 0.1m;
    public int Levels { get; init; } = 10;
    public decimal BookAlpha { get; init; } = 0.2m;
    public decimal MinImbalance { get; init; } = 0.35m;
    public decimal MinFlow { get; init; } = 0.35m;
    public decimal ExcursionBps { get; init; } = 5m;
    public decimal MaxSpreadBps { get; init; } = 0.5m;
    public decimal StopBps { get; init; } = 10m;
    public decimal TargetBps { get; init; } = 20m;
    public int MaxHoldSeconds { get; init; } = 30;
    public int CooldownSeconds { get; init; } = 600;
    public TimeSpan SessionEndUtc { get; init; } = TimeSpan.FromHours(3);

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(MarketKey.Value) || Size <= 0m || Levels is < 2 or > 25)
        {
            throw new ArgumentException("Specify a market, positive size and 2–25 levels.");
        }

        if (BookAlpha is <= 0m or > 1m || MinImbalance is <= 0m or >= 1m || MinFlow is <= 0m or >= 1m)
        {
            throw new ArgumentException("Alpha must be in (0,1] and signal thresholds in (0,1).");
        }

        if (ExcursionBps <= 0m || MaxSpreadBps <= 0m || StopBps <= 0m || TargetBps <= 0m)
        {
            throw new ArgumentException("All basis point thresholds must be positive.");
        }

        if (MaxHoldSeconds is < 1 or > 86400 || CooldownSeconds is < 1 or > 86400 ||
            SessionEndUtc <= TimeSpan.FromMinutes(6) || SessionEndUtc > TimeSpan.FromDays(1))
        {
            throw new ArgumentException("Check the holding time, cooldown and UTC session end.");
        }
    }
}
