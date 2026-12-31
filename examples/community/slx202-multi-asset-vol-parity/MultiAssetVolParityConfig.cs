// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Trading;

namespace Slx202.MultiAssetVolParity;

/// <summary>Lookbacks and cadence count complete triples. Exposures and drawdowns are fractions of equity.</summary>
public sealed record MultiAssetVolParityConfig : StrategyConfig
{
    public int FastPeriod { get; init; } = 60;

    public int SlowPeriod { get; init; } = 180;

    public decimal StopAtr { get; init; } = 6m;

    public int RebalanceBars { get; init; } = 6;

    public decimal Drift { get; init; } = 0.05m;

    public decimal AssetCap { get; init; } = 0.40m;

    public decimal GrossLimit { get; init; } = 0.90m;

    public decimal DrawdownTrigger { get; init; } = 0.10m;

    public decimal RecoveryDrawdown { get; init; } = 0.05m;

    public decimal DefensiveScale { get; init; } = 0.50m;

    internal void Validate()
    {
        if (FastPeriod < 1 || SlowPeriod <= FastPeriod || StopAtr <= 0m || RebalanceBars < 1)
        {
            throw new ArgumentException("Use positive periods and stop distance with fast EMA shorter than slow EMA.");
        }

        if (GrossLimit is <= 0m or >= 1m || AssetCap <= 0m || AssetCap > GrossLimit
            || DefensiveScale is <= 0m or >= 1m || Drift < 0m || Drift >= AssetCap * DefensiveScale)
        {
            throw new ArgumentException("Check the cash buffer, position cap, defensive scale and drift threshold.");
        }

        if (RecoveryDrawdown < 0m || RecoveryDrawdown >= DrawdownTrigger || DrawdownTrigger >= 1m)
        {
            throw new ArgumentException("Recovery drawdown must be below the trigger and both must be below one.");
        }
    }
}
