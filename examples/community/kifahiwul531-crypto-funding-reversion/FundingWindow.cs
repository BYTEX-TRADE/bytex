namespace Bytex.Community.FundingReversion;

/// <summary>Score a signed settlement against the preceding N observations, then roll the window.</summary>
public sealed class FundingWindow
{
    private readonly Queue<decimal> _history = new();
    private readonly int _period;

    public FundingWindow(int period)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
    }

    public int Count => _history.Count;

    public void Reset() => _history.Clear();

    /// <returns>Population z-score, or null during warm-up or when the baseline has no dispersion.</returns>
    public decimal? Update(decimal rate)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Math.Abs(rate), 1m);

        // Center before squaring. Work in units of 1e-8 so even a one-unit deviation
        // in the archived rates leaves ample decimal precision for the variance.
        decimal sample = rate * 100_000_000m;
        decimal? score = null;
        if (_history.Count == _period)
        {
            decimal mean = _history.Average();
            decimal squares = 0m;
            foreach (decimal previous in _history)
            {
                decimal delta = previous - mean;
                squares += delta * delta;
            }

            decimal deviation = SquareRoot(squares / _period);
            if (deviation > 0m)
            {
                score = (sample - mean) / deviation;
            }

            _history.Dequeue();
        }

        _history.Enqueue(sample);
        return score;
    }

    public static decimal SquareRoot(decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (value == 0m)
        {
            return 0m;
        }

        // Newton iteration from an upper bound. Stop when rounding no longer decreases it.
        decimal estimate = value > 1m ? value / 2m + 0.5m : 1m;
        while (true)
        {
            decimal next = (estimate + value / estimate) / 2m;
            if (next >= estimate)
            {
                return estimate;
            }

            estimate = next;
        }
    }
}
