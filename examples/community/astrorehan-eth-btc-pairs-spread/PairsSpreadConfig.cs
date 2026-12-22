using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Astrorehan.EthBtcPairsSpread;

public sealed record PairsSpreadConfig : StrategyConfig
{
    public int Lookback { get; init; } = 84;
    public decimal EntryZ { get; init; } = 2m;
    public decimal ExitZ { get; init; } = 0.5m;
    public decimal StopZ { get; init; } = 3.5m;
    public decimal MinCorrelation { get; init; } = 0.70m;
    public int MaxHoldingBars { get; init; } = 42;
    public decimal LegNotionalUsdt { get; init; } = 25000m;
    public UnixNanos? FlattenAt { get; init; }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Lookback, 3);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxHoldingBars);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(LegNotionalUsdt);
        if (ExitZ < 0m || ExitZ >= EntryZ || EntryZ >= StopZ)
        {
            throw new ArgumentException("Expected 0 <= ExitZ < EntryZ < StopZ.");
        }

        if (MinCorrelation is <= 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(MinCorrelation));
        }
    }
}
