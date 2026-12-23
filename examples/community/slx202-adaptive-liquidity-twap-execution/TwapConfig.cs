// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Slx202.AdaptiveLiquidityTwap;

public sealed record TwapConfig : StrategyConfig
{
    public required MarketKey Market { get; init; }
    public decimal ParentQuantity { get; init; } = 6m;
    public int Slices { get; init; } = 6;
    public int StartHourUtc { get; init; } = 6;
    public int FastHours { get; init; } = 12;
    public int SlowHours { get; init; } = 96;
    public int VolumeHours { get; init; } = 24;
    public decimal ShockRatio { get; init; } = 1.35m;
    public decimal ThinVolumeRatio { get; init; } = 0.6m;
    public decimal PassiveAtr { get; init; } = 0.20m;
    public bool PassiveEnabled { get; init; } = true;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Market.Value) || ParentQuantity is <= 0m or > 1000m ||
            Slices is < 2 or > 12 || StartHourUtc < 0 || StartHourUtc > 24 - 2 * Slices)
        {
            throw new ArgumentException("Choose a positive parent and two-hour slots within the UTC day.");
        }

        if (FastHours < 2 || SlowHours <= FastHours || SlowHours > 720 || VolumeHours is < 2 or > 720 ||
            ShockRatio is <= 1m or > 5m || ThinVolumeRatio is <= 0m or > 1m || PassiveAtr is <= 0m or > 1m)
        {
            throw new ArgumentException("Check ATR periods, volatility and volume thresholds, and limit offset.");
        }
    }
}
