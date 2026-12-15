// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model.Data;
using Bytex.Core.Trading;

namespace Slx202;

public sealed record OkxPostOnlyOcoConfig : StrategyConfig
{
    public required CandleSeries Series { get; init; }

    public decimal MinAdx { get; init; } = 20m;

    public decimal MaxAtrFraction { get; init; } = 0.03m;

    public decimal PullbackAtr { get; init; } = 0.5m;

    public decimal StopAtr { get; init; } = 3m;

    public decimal TargetAtr { get; init; } = 6m;

    public int EntryTtlBars { get; init; } = 4;

    public decimal RiskFraction { get; init; } = 0.005m;

    public decimal MaxAllocation { get; init; } = 0.25m;

    internal void Validate()
    {
        if (Series != CandleSeries.Parse("bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider")
            && Series != CandleSeries.Parse("bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider"))
        {
            throw new ArgumentException("Choose OKX spot BTC-USDT or ETH-USDT on the provider's four-hour series.");
        }

        if (MinAdx is < 0m or > 100m || MaxAtrFraction is <= 0m or > 1m || EntryTtlBars < 1
            || PullbackAtr <= 0m || StopAtr <= 0m || TargetAtr <= 0m)
        {
            throw new ArgumentException("Invalid trend threshold, ATR multiple or bid lifetime.");
        }

        if (RiskFraction is <= 0m or > 1m || MaxAllocation is <= 0m or > 1m)
        {
            throw new ArgumentException("Risk and allocation must be positive fractions up to one.");
        }
    }
}
