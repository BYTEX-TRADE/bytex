// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202;

public sealed record HyperliquidGtdStopBreakoutConfig : StrategyConfig
{
    public required CandleSeries Series { get; init; }

    public required UnixNanos SessionEnd { get; init; }

    public int ChannelBars { get; init; } = 12;

    public decimal CompressionRatio { get; init; } = 0.75m;

    public int TtlBars { get; init; } = 4;

    public decimal LimitBufferAtr { get; init; } = 0.35m;

    public decimal InitialStopAtr { get; init; } = 2m;

    public decimal TrailAtr { get; init; } = 3m;

    public decimal RiskFraction { get; init; } = 0.005m;

    public decimal MaxAllocation { get; init; } = 0.5m;

    internal void Validate()
    {
        if (Series != CandleSeries.Parse("bx-candle:v2/HYPERLIQUID/BTC-PERP/hour/4/last/provider")
            || OmsType != OmsType.Netting || !ManageGtdExpiry || SessionEnd <= UnixNanos.Zero)
        {
            throw new ArgumentException("Use BTC-PERP four-hour provider bars, netting, managed GTD expiry and a session end.");
        }

        if (ChannelBars is < 2 or > 500 || CompressionRatio is <= 0m or >= 1m || TtlBars is < 2 or > 500
            || LimitBufferAtr is <= 0m or > 10m || InitialStopAtr is <= 0m or > 100m || TrailAtr is <= 0m or > 100m)
        {
            throw new ArgumentException("Invalid channel, duration or volatility multiple.");
        }

        if (RiskFraction is <= 0m or > 1m || MaxAllocation is <= 0m or > 1m)
        {
            throw new ArgumentException("Risk and notional allocation must be positive fractions up to one.");
        }
    }
}
