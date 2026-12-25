using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Slx202.MultiVenueEthMaker;

/// <summary>Signed Binance premium and strictly lagged local range estimates.</summary>
internal readonly record struct RelativeValue(
    decimal GapBps, decimal Score, decimal ChangeBps,
    decimal BinanceMove, decimal OkxMove, decimal BinanceWidth, decimal OkxWidth);

internal sealed class VenueSpread
{
    private readonly record struct Observation(
        decimal Premium, decimal BinanceClose, decimal OkxClose, decimal BinanceRange, decimal OkxRange);

    private readonly Queue<Observation> _history = new();
    private readonly int _length;
    private long _last;

    public VenueSpread(int length)
    {
        _length = length;
    }

    public void Clear()
    {
        _last = 0;
        _history.Clear();
    }

    public RelativeValue? Observe(Bar binance, Bar okx)
    {
        long time = binance.EventTime.Value;
        if (time != okx.EventTime.Value || time <= _last)
        {
            throw new ArgumentException("Expected a new pair of synchronized venue closes.");
        }

        if (time - _last != 4 * UnixNanos.NanosPerHour)
        {
            _history.Clear();
        }

        _last = time;
        decimal a = binance.Close.Value;
        decimal b = okx.Close.Value;
        Observation current = new(10_000m * (a / b - 1m), a, b,
            (binance.High.Value - binance.Low.Value) / a,
            (okx.High.Value - okx.Low.Value) / b);

        RelativeValue? value = null;
        if (_history.Count == _length)
        {
            // A bad closing print should not set next week's center or scale.
            decimal center = Median(_history.Select(x => x.Premium));
            decimal mad = Median(_history.Select(x => Math.Abs(x.Premium - center)));
            decimal scale = Math.Max(0.5m, 1.4826m * mad);
            decimal gap = current.Premium - center;
            Observation previous = _history.Last();
            value = new RelativeValue(gap, gap / scale, current.Premium - previous.Premium,
                a / previous.BinanceClose - 1m, b / previous.OkxClose - 1m,
                Median(_history.Select(x => x.BinanceRange)),
                Median(_history.Select(x => x.OkxRange)));
            _history.Dequeue();
        }

        _history.Enqueue(current);
        return value;
    }

    private static decimal Median(IEnumerable<decimal> samples)
    {
        decimal[] sorted = samples.ToArray();
        Array.Sort(sorted);
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2m;
    }
}
