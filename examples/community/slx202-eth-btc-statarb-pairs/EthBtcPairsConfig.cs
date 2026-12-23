// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.EthBtcPairs;

public sealed record EthBtcPairsConfig : StrategyConfig
{
    public EthBtcPairsConfig()
    {
        OmsType = OmsType.Netting;
    }

    public int Lookback { get; init; } = 84;
    public int FastBars { get; init; } = 6;
    public decimal MaxVolRatio { get; init; } = 1.5m;
    public decimal MaxEfficiency { get; init; } = 0.25m;
    public decimal EntryZ { get; init; } = 2m;
    public decimal ExitZ { get; init; } = 0.5m;
    public decimal StopZ { get; init; } = 3.5m;
    public int MaxHoldBars { get; init; } = 18;
    public decimal LegFraction { get; init; } = 0.10m;
    public decimal MaxDrawdown { get; init; } = 0.08m;
    public UnixNanos? FlattenAt { get; init; }

    internal void Validate()
    {
        if (OmsType != OmsType.Netting || Lookback < 4 || FastBars < 2 || FastBars >= Lookback - 1 || MaxHoldBars < 1)
        {
            throw new ArgumentException("Use netting, a positive holding period and 2 <= fastBars < lookback - 1.");
        }

        if (ExitZ < 0m || EntryZ <= ExitZ || StopZ <= EntryZ ||
            MaxEfficiency is <= 0m or > 1m || MaxVolRatio <= 0m)
        {
            throw new ArgumentException("Require 0 <= exitZ < entryZ < stopZ, efficiency in (0,1] and positive volatility limit.");
        }

        if (LegFraction is <= 0m or > 0.5m || MaxDrawdown is <= 0m or >= 1m)
        {
            throw new ArgumentException("Cap each leg at half the free balance and set drawdown strictly between zero and one.");
        }
    }
}
