namespace ReboundSpeed;

/// <summary>What the detector saw when price first got back to the middle of a fall.</summary>
/// <param name="Peak">Highest high of the lookback window.</param>
/// <param name="Trough">Lowest low since that high. The strategy puts its stop here.</param>
/// <param name="FallBars">Bars from the peak to the trough.</param>
/// <param name="RiseBars">Bars from the trough to the bar that closed at or above the midpoint.</param>
public sealed record Rebound(decimal Peak, decimal Trough, int FallBars, int RiseBars)
{
    /// <summary>True when half of the fall came back in no more bars than the fall took.</summary>
    public bool IsFast => RiseBars <= FallBars;
}

/// <summary>
/// Compares how long a fall took with how long price needed to win half of it back.
/// Reads closed bars only and reports each trough at most once.
/// </summary>
public sealed class ReboundDetector
{
    private readonly int _lookback;
    private readonly decimal _minDrop;
    private readonly int _minFallBars;
    private readonly Queue<(long Index, decimal High, decimal Low)> _window = new();
    private long _index = -1;
    private long _reportedTrough = -1;

    public ReboundDetector(int lookbackBars, decimal minDrop, int minFallBars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lookbackBars, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(minDrop, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(minDrop, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThan(minFallBars, 1);
        _lookback = lookbackBars;
        _minDrop = minDrop;
        _minFallBars = minFallBars;
    }

    /// <summary>True once the window holds a full lookback.</summary>
    public bool IsReady => _window.Count == _lookback;

    /// <summary>Takes one closed bar. Returns the rebound it completes, fast or slow, or null.</summary>
    public Rebound? Update(decimal high, decimal low, decimal close)
    {
        _index++;
        _window.Enqueue((_index, high, low));
        if (_window.Count > _lookback)
        {
            _window.Dequeue();
        }

        if (!IsReady)
        {
            return null;
        }

        // The latest of equal highs, then the latest of equal lows after it.
        (long Index, decimal Price) peak = (-1, 0m);
        (long Index, decimal Price) trough = (-1, 0m);
        foreach ((long index, decimal barHigh, decimal barLow) in _window)
        {
            if (peak.Index < 0 || barHigh >= peak.Price)
            {
                peak = (index, barHigh);
                trough = (index, barLow);
            }
            else if (barLow <= trough.Price)
            {
                trough = (index, barLow);
            }
        }

        int fall = (int)(trough.Index - peak.Index);
        int rise = (int)(_index - trough.Index);
        if (rise == 0 || fall < _minFallBars || trough.Index == _reportedTrough ||
            peak.Price <= 0m || (peak.Price - trough.Price) / peak.Price < _minDrop ||
            close < (peak.Price + trough.Price) / 2m)
        {
            return null;
        }

        _reportedTrough = trough.Index;
        return new Rebound(peak.Price, trough.Price, fall, rise);
    }

    public void Reset()
    {
        _window.Clear();
        _index = -1;
        _reportedTrough = -1;
    }
}
