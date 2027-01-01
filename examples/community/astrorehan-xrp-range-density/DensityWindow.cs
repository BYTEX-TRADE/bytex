namespace Astrorehan.XrpRangeDensity;

public sealed class DensityWindow
{
    private const int Lookback = 12;
    private const int SizingPeriod = 18;
    private readonly Queue<(decimal Range, decimal Volume)> _recent = new();
    private readonly Queue<decimal> _ranges = new();
    private decimal? _close;
    private decimal _high;
    private decimal _low;
    private int _lastMove;

    public (int Side, decimal MeanRange) Observe(decimal high, decimal low, decimal close, decimal volume)
    {
        int side = 0;
        if (_close is { } previous)
        {
            decimal range = Math.Max(high, previous) - Math.Min(low, previous);
            // Use a complete sizing window before evaluating the first trigger.
            if (_ranges.Count == SizingPeriod)
            {
                int reversal = close > _high && _lastMove < 0 ? 1 : close < _low && _lastMove > 0 ? -1 : 0;
                if (reversal != 0 && IsDenseExpansion(range, volume))
                {
                    side = reversal;
                }
                _ranges.Dequeue();
            }

            _lastMove = Math.Sign(close - previous);
            _ranges.Enqueue(range);
            if (_recent.Count == Lookback)
            {
                _recent.Dequeue();
            }
            _recent.Enqueue((range, volume));
        }

        _high = high;
        _low = low;
        _close = close;
        return (side, side == 0 ? 0m : _ranges.Average());
    }

    private bool IsDenseExpansion(decimal range, decimal volume)
    {
        decimal[] sorted = _recent.Select(bar => bar.Range).Order().ToArray();
        if (2m * range <= sorted[Lookback / 2 - 1] + sorted[Lookback / 2])
        {
            return false;
        }

        // Compare volume per unit of true range without division or rounding.
        // A tie contributes no vote. Require nine strict wins out of twelve.
        int wins = _recent.Count(bar => volume * bar.Range > bar.Volume * range);
        return wins >= 9;
    }
}
