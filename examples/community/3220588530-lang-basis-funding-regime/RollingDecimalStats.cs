using System.Globalization;

namespace Bytex.Community.BasisFundingRegime;

/// <summary>
/// Deterministic fixed-point decimal mathematics helpers. Avoids binary floating-point rounding across platforms.
/// </summary>
public static class DecimalMath
{
    private const decimal ConvergenceEpsilon = 0.0000000000000000000001m;

    /// <summary>
    /// Computes the non-negative square root of a decimal value using Newton-Raphson iteration in fixed-point decimal.
    /// </summary>
    public static decimal Sqrt(decimal value)
    {
        if (value < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Square root requires a non-negative decimal.");
        }

        if (value == 0m)
        {
            return 0m;
        }

        decimal current = value >= 1m ? value / 2m : 1m;
        if (current == 0m)
        {
            current = value;
        }

        for (int i = 0; i < 40; i++)
        {
            decimal next = (current + value / current) / 2m;
            if (Math.Abs(next - current) <= ConvergenceEpsilon)
            {
                return next;
            }

            current = next;
        }

        return current;
    }

    public static decimal Clamp(decimal value, decimal min, decimal max) =>
        value < min ? min : value > max ? max : value;

    public static decimal SafeDivide(decimal numerator, decimal denominator, decimal fallback = 0m) =>
        denominator == 0m ? fallback : numerator / denominator;

    public static decimal FloorToStep(decimal value, decimal step)
    {
        if (step <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(step), step, "Step must be positive.");
        }

        if (value <= 0m)
        {
            return 0m;
        }

        return Math.Floor(value / step) * step;
    }

    public static string FormatFixed(decimal value, int decimals = 2) =>
        value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}

/// <summary>
/// Fixed-size rolling statistics window implemented purely in <see cref="decimal"/> arithmetic.
/// Computes mean, population variance, standard deviation, and z-score without floating-point drift.
/// </summary>
public sealed class RollingDecimalStats
{
    private readonly decimal[] _buffer;
    private int _head;
    private int _count;

    public RollingDecimalStats(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _buffer = new decimal[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count => _count;

    public bool IsFull => _count == _buffer.Length;

    public decimal Mean { get; private set; }

    public decimal Variance { get; private set; }

    public decimal StandardDeviation { get; private set; }

    public decimal Latest { get; private set; }

    public void Add(decimal value)
    {
        _buffer[_head] = value;
        _head = (_head + 1) % _buffer.Length;
        if (_count < _buffer.Length)
        {
            _count++;
        }

        Latest = value;
        Recompute();
    }

    public decimal ZScore(decimal value)
    {
        if (_count < 2 || StandardDeviation <= 0m)
        {
            return 0m;
        }

        return (value - Mean) / StandardDeviation;
    }

    public void Reset()
    {
        Array.Clear(_buffer);
        _head = 0;
        _count = 0;
        Mean = 0m;
        Variance = 0m;
        StandardDeviation = 0m;
        Latest = 0m;
    }

    private void Recompute()
    {
        if (_count == 0)
        {
            Mean = 0m;
            Variance = 0m;
            StandardDeviation = 0m;
            return;
        }

        decimal sum = 0m;
        for (int i = 0; i < _count; i++)
        {
            sum += _buffer[i];
        }

        decimal mean = sum / _count;
        decimal sumSq = 0m;
        for (int i = 0; i < _count; i++)
        {
            decimal diff = _buffer[i] - mean;
            sumSq += diff * diff;
        }

        decimal variance = sumSq / _count;
        Mean = mean;
        Variance = variance;
        StandardDeviation = DecimalMath.Sqrt(variance);
    }
}
