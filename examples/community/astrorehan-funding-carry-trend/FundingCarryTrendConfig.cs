using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Astrorehan.FundingCarry;

public sealed record FundingCarryTrendConfig : StrategyConfig
{
    public required CandleSeries CandleSeries { get; init; }

    public required UnixNanos FlattenAt { get; init; }

    public int FastBars { get; init; } = 12;

    public int SlowBars { get; init; } = 42;

    public int AtrBars { get; init; } = 18;

    public decimal EntryAtr { get; init; } = 0.5m;

    public decimal StopAtr { get; init; } = 3m;

    public int FundingPeriods { get; init; } = 3;

    public decimal CrowdingRate { get; init; } = 0.0001m;

    public decimal RiskFraction { get; init; } = 0.005m;
}
