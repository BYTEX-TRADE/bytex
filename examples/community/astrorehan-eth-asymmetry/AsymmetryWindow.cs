namespace Astrorehan.EthAsymmetry;

public sealed class AsymmetryWindow
{
    private const int Week = 42;
    private const int RangeLength = 18;
    private readonly Queue<(decimal Delta, decimal Volume)> _history = new();
    private readonly Queue<decimal> _ranges = new();
    private decimal? _close;
    private decimal _high;
    private decimal _low;
    private int _previousSignal;

    public (int Side, decimal MeanRange) Observe(decimal high, decimal low, decimal close, decimal volume)
    {
        int signal = 0;
        if (_close is { } prior)
        {
            // Size from the latest range, but keep the trigger out of its own reference week.
            _ranges.Enqueue(Math.Max(high, prior) - Math.Min(low, prior));
            if (_ranges.Count > RangeLength)
            {
                _ranges.Dequeue();
            }
            if (_history.Count == Week)
            {
                signal = Signal(high, low, close, volume);
                _history.Dequeue();
            }
            _history.Enqueue((close - prior, volume));
        }

        _high = high;
        _low = low;
        _close = close;
        int side = signal == _previousSignal ? 0 : signal;
        _previousSignal = signal;
        return (side, _ranges.Count == RangeLength ? _ranges.Average() : 0m);
    }

    private int Signal(decimal high, decimal low, decimal close, decimal volume)
    {
        decimal span = high - low;
        if (4m * (close - low) <= span || 4m * (high - close) <= span)
        {
            return 0;
        }

        int breakout = close > _high ? 1 : close < _low ? -1 : 0;
        if (breakout == 0)
        {
            return 0;
        }

        decimal up = 0m;
        decimal down = 0m;
        foreach (var (delta, _) in _history)
        {
            if (delta > 0m)
            {
                up += delta * delta;
            }
            else
            {
                down += delta * delta;
            }
        }
        if (breakout > 0 ? up <= 2m * down : down <= 2m * up)
        {
            return 0;
        }

        decimal[] sorted = _history.Select(item => item.Volume).Order().ToArray();
        decimal median = (sorted[Week / 2 - 1] + sorted[Week / 2]) / 2m;
        return volume > median ? breakout : 0;
    }
}
