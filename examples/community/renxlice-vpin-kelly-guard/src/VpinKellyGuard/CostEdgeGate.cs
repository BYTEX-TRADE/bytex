namespace Renxlice.VpinKellyGuard;

/// <summary>
/// Microstructure execution cost filter ensuring expected mean-reversion excursion exceeds
/// a configurable multiple of round-trip taker fees plus modeled slippage.
/// </summary>
public sealed class CostEdgeGate
{
    private readonly decimal _roundTripCostBps;
    private readonly decimal _minEdgeToCostRatio;

    public CostEdgeGate(decimal roundTripCostBps, decimal minEdgeToCostRatio)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(roundTripCostBps);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(minEdgeToCostRatio, 0m);

        _roundTripCostBps = roundTripCostBps;
        _minEdgeToCostRatio = minEdgeToCostRatio;
    }

    public decimal RequiredEdgeBps => _roundTripCostBps * _minEdgeToCostRatio;

    public long EvaluatedCount { get; private set; }

    public long BlockedCount { get; private set; }

    public static decimal ExpectedExcursionBps(decimal entryPrice, decimal targetPrice)
    {
        if (entryPrice <= 0m)
        {
            return 0m;
        }

        return (Math.Abs(targetPrice - entryPrice) / entryPrice) * 10_000m;
    }

    public bool AllowsEntry(decimal entryPrice, decimal targetPrice)
    {
        EvaluatedCount++;
        decimal expectedBps = ExpectedExcursionBps(entryPrice, targetPrice);
        if (expectedBps < RequiredEdgeBps)
        {
            BlockedCount++;
            return false;
        }

        return true;
    }

    public void Reset()
    {
        EvaluatedCount = 0;
        BlockedCount = 0;
    }
}
