namespace Astrorehan.BtcImpulse;

public readonly record struct Snapshot(decimal High, decimal Low, decimal Close, decimal Confirmation);

public sealed class ImpulseWindow
{
    private readonly Queue<decimal> _week = new(42);
    private readonly decimal[] _sorted = new decimal[42];
    private Snapshot? _previous;
    private int _lastMove;
    private int _lastSignal;

    public (int Side, decimal MeanRange) Update(Snapshot current)
    {
        if (_previous is not { } prior)
        {
            _previous = current;
            return default;
        }

        decimal range = Math.Max(current.High, prior.Close) - Math.Min(current.Low, prior.Close);
        int move = Math.Sign(current.Close - prior.Close);
        int signal = 0;
        if (_week.Count == 42)
        {
            // Ranks 21 and 22 sum to twice the median of the *previous* week.
            _week.CopyTo(_sorted, 0);
            Array.Sort(_sorted);
            if (range >= _sorted[20] + _sorted[21] && move == _lastMove
                && move == Math.Sign(current.Confirmation - prior.Confirmation))
            {
                decimal quarter = (current.High - current.Low) / 4m;
                if (move > 0 && current.Close > prior.High && current.Close >= current.High - quarter)
                {
                    signal = 1;
                }
                else if (move < 0 && current.Close < prior.Low && current.Close <= current.Low + quarter)
                {
                    signal = -1;
                }
            }
            _week.Dequeue();
        }

        _week.Enqueue(range);
        _previous = current;
        _lastMove = move;
        int fresh = signal == _lastSignal ? 0 : signal;
        _lastSignal = signal;
        // Unlike the threshold, the sizing window includes the current impulse.
        return (fresh, _week.Count >= 18 ? _week.TakeLast(18).Average() : 0m);
    }
}
