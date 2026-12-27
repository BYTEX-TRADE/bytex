namespace Kifahiwul531.FundingRateReversion;

/// <summary>
/// Exact decimal mathematical helpers and rolling funding-rate statistics.
/// Avoids IEEE-754 floating-point arithmetic across all signal and sizing paths.
/// </summary>
public static class DecimalMath
{
    /// <summary>
    /// Computes the square root of a non-negative decimal using Newton-Raphson iteration.
    /// </summary>
    public static decimal Sqrt(decimal value, decimal epsilon = 0.0000000000000000000001m)
    {
        if (value < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Square root input must be non-negative.");
        }

        if (value == 0m)
        {
            return 0m;
        }

        // Scale-aware initial guess in decimal arithmetic.
        decimal current = value >= 1m ? value / 2m : 1m;
        if (current == 0m)
        {
            current = value;
        }

        for (int i = 0; i < 64; i++)
        {
            decimal next = (current + (value / current)) / 2m;
            if (Math.Abs(next - current) <= epsilon)
            {
                return next;
            }

            current = next;
        }

        return current;
    }
}

/// <summary>
/// Fixed-capacity rolling window over perpetual funding rates computing exact decimal mean,
/// sample standard deviation, and z-score.
/// </summary>
public sealed class RollingFundingWindow
{
    private readonly decimal[] _buffer;
    private int _head;
    private int _count;

    public RollingFundingWindow(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        _buffer = new decimal[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count => _count;

    public bool IsReady => _count == _buffer.Length;

    public decimal Latest { get; private set; }

    public decimal Mean { get; private set; }

    public decimal StdDev { get; private set; }

    public decimal ZScore { get; private set; }

    public void Add(decimal rate)
    {
        _buffer[_head] = rate;
        _head = (_head + 1) % _buffer.Length;
        if (_count < _buffer.Length)
        {
            _count++;
        }

        Latest = rate;
        Recompute();
    }

    public void Reset()
    {
        Array.Clear(_buffer);
        _head = 0;
        _count = 0;
        Latest = 0m;
        Mean = 0m;
        StdDev = 0m;
        ZScore = 0m;
    }

    private void Recompute()
    {
        if (_count == 0)
        {
            Mean = 0m;
            StdDev = 0m;
            ZScore = 0m;
            return;
        }

        decimal sum = 0m;
        for (int i = 0; i < _count; i++)
        {
            sum += _buffer[i];
        }

        decimal mean = sum / _count;
        Mean = mean;

        if (_count < 2)
        {
            StdDev = 0m;
            ZScore = 0m;
            return;
        }

        decimal sumSq = 0m;
        for (int i = 0; i < _count; i++)
        {
            decimal diff = _buffer[i] - mean;
            sumSq += diff * diff;
        }

        decimal variance = sumSq / (_count - 1);
        decimal stdDev = DecimalMath.Sqrt(variance);
        StdDev = stdDev;
        ZScore = stdDev > 0m ? (Latest - mean) / stdDev : 0m;
    }
}
