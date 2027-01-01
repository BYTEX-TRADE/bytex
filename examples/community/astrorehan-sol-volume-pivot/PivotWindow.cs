namespace Astrorehan.VolumePivot;

/// <summary>One week of completed four-hour candles and a three-day true range mean.</summary>
public sealed class PivotWindow
{
    private const int Week = 42;
    private readonly Queue<(decimal Midpoint, decimal Volume)> _history = new(Week);
    private readonly Queue<decimal> _ranges = new(18);
    private readonly decimal[] _volumes = new decimal[Week];
    private decimal _previousClose;
    private int _lastSide;

    public (int Side, decimal MeanRange) Observe(decimal high, decimal low, decimal close, decimal volume)
    {
        if (_history.Count > 0)
        {
            if (_ranges.Count == 18)
            {
                _ranges.Dequeue();
            }
            _ranges.Enqueue(Math.Max(high, _previousClose) - Math.Min(low, _previousClose));
        }

        // Freeze the pivot and the volume threshold before inserting the signal candle.
        int side = 0;
        if (_history.Count == Week)
        {
            int index = 0;
            int busiest = 0;
            decimal pivot = 0m;
            foreach (var prior in _history)
            {
                _volumes[index] = prior.Volume;
                if (index == 0 || prior.Volume > _volumes[busiest])
                {
                    busiest = index;
                    pivot = prior.Midpoint;
                }
                index++;
            }

            Array.Sort(_volumes);
            decimal median = (_volumes[20] + _volumes[21]) / 2m;
            if (Week - busiest >= 3 && volume > median)
            {
                if (_previousClose <= pivot && close > pivot)
                {
                    side = 1;
                }
                else if (_previousClose >= pivot && close < pivot)
                {
                    side = -1;
                }
            }
            _history.Dequeue();
        }

        _history.Enqueue(((high + low) / 2m, volume));
        _previousClose = close;
        int fresh = side == _lastSide ? 0 : side;
        _lastSide = side;
        return (fresh, _ranges.Count == 18 ? _ranges.Average() : 0m);
    }
}
