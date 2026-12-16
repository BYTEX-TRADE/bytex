namespace Astrorehan.FundingSqueeze;

public sealed class Squeeze
{
    private readonly Queue<decimal> _closes = new();
    private readonly Queue<decimal> _ranges = new();
    private decimal? _last;
    private int _priorSide;

    public (int Side, decimal Distance)? Observe(decimal high, decimal low, decimal close, decimal funding)
    {
        if (_last is { } previous)
        {
            _ranges.Enqueue(Math.Max(previous, high) - Math.Min(previous, low));
            if (_ranges.Count > 18)
            {
                _ranges.Dequeue();
            }
        }
        _last = close;

        // Compare with the preceding 48 hours before sliding the window.
        int side = 0;
        if (_ranges.Count == 18)
        {
            if (funding < 0m && close > _closes.Max())
            {
                side = 1;
            }
            else if (funding > 0m && close < _closes.Min())
            {
                side = -1;
            }
        }

        _closes.Enqueue(close);
        if (_closes.Count > 12)
        {
            _closes.Dequeue();
        }

        bool fresh = side != 0 && side != _priorSide;
        _priorSide = side;
        return fresh ? (side, 1.5m * _ranges.Average()) : null;
    }
}
