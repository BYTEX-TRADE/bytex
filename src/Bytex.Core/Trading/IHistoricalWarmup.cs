using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Core.Trading;

/// <summary>
/// A strategy that evaluates selected pre-window candles before the first trading event.
/// Called once before start, only by the explicit historical runner. Report each evaluated
/// candle after consumption so that discarded candidates do not enter the input receipt.
/// </summary>
public interface IHistoricalWarmup
{
    void Prepare(IReadOnlyList<Bar> candidates, Action<Bar> onConsumed);
}

/// <summary>Semantic tie-breaks from the strategy document, independent of archive or read order.</summary>
public interface IHistoricalStreamOrder
{
    IReadOnlyList<MarketKey> Markets { get; }
    IReadOnlyList<CandleSeries> Series { get; }
}
