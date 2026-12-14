using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Base class for indicators. Subclasses implement <see cref="UpdateRaw"/> for single-value inputs
/// and may override the bar update for indicators that need the full OHLCV.
/// </summary>
public abstract class Indicator : IIndicator
{
    protected Indicator(string name, PriceType priceType = PriceType.Last)
    {
        Name = name;
        PriceType = priceType;
    }

    public string Name { get; }

    public PriceType PriceType { get; }

    public bool HasInputs { get; protected set; }

    public bool IsInitialized { get; protected set; }

    public virtual void Update(Bar bar) => UpdateRaw(bar.Close.Value);

    public virtual void Update(QuoteTick tick) => UpdateRaw(tick.ExtractPrice(PriceType == PriceType.Last ? PriceType.Mid : PriceType).Value);

    public virtual void Update(TradeTick tick) => UpdateRaw(tick.Price.Value);

    public abstract void UpdateRaw(decimal value);

    public virtual void Reset()
    {
        HasInputs = false;
        IsInitialized = false;
    }

    public override string ToString() => Name;
}

/// <summary>
/// Fixed-capacity ring buffer of decimals, oldest first when enumerated.
/// </summary>
public sealed class RollingWindow
{
    private readonly decimal[] _buffer;
    private int _head;

    public RollingWindow(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _buffer = new decimal[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count { get; private set; }

    public bool IsFull => Count == _buffer.Length;

    public decimal Sum { get; private set; }

    public void Add(decimal value)
    {
        if (IsFull)
        {
            Sum -= _buffer[_head];
        }
        else
        {
            Count++;
        }

        _buffer[_head] = value;
        Sum += value;
        _head = (_head + 1) % _buffer.Length;
    }

    /// <summary>Index 0 is the oldest value.</summary>
    public decimal this[int index]
    {
        get
        {
            if (index < 0 || index >= Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            int start = IsFull ? _head : 0;
            return _buffer[(start + index) % _buffer.Length];
        }
    }

    public decimal Latest => Count == 0 ? 0m : this[Count - 1];

    public decimal Oldest => Count == 0 ? 0m : this[0];

    public decimal Max()
    {
        decimal max = decimal.MinValue;
        for (int i = 0; i < Count; i++)
        {
            max = Math.Max(max, this[i]);
        }

        return max;
    }

    public decimal Min()
    {
        decimal min = decimal.MaxValue;
        for (int i = 0; i < Count; i++)
        {
            min = Math.Min(min, this[i]);
        }

        return min;
    }

    public decimal Average => Count == 0 ? 0m : Sum / Count;

    public decimal StandardDeviation()
    {
        if (Count == 0)
        {
            return 0m;
        }

        decimal mean = Average;
        decimal variance = 0m;
        for (int i = 0; i < Count; i++)
        {
            decimal d = this[i] - mean;
            variance += d * d;
        }

        return DecimalMath.Sqrt(variance / Count);
    }

    public void Clear()
    {
        Count = 0;
        _head = 0;
        Sum = 0m;
        Array.Clear(_buffer);
    }
}

public static class DecimalMath
{
    /// <summary>ln(2) to the digits decimal can carry.</summary>
    private const decimal Ln2 = 0.6931471805599453094172321215m;

    /// <summary>ln(10) to the digits decimal can carry.</summary>
    private const decimal Ln10 = 2.302585092994045684017991454m;

    public static decimal Sqrt(decimal value)
    {
        if (value < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        if (value == 0m)
        {
            return 0m;
        }

        decimal x = (decimal)Math.Sqrt((double)value);
        for (int i = 0; i < 4; i++)
        {
            x = (x + value / x) / 2m;
        }

        return x;
    }

    /// <summary>
    /// Base-10 logarithm, in decimal rather than double: an indicator that takes a logarithm of a ratio still has to
    /// produce the same number on every machine, and <see cref="Math.Log10(double)"/> is only required to be close.
    ///
    /// <para>
    /// The argument is scaled by powers of two into [1, 2), and ln(m) is the atanh series
    /// <c>2 * (z + z^3/3 + z^5/5 + ...)</c> with <c>z = (m - 1) / (m + 1)</c> - at most 1/3 there, so the series
    /// reaches decimal's precision in well under a hundred terms. ln(x) is then ln(m) plus the power of two times
    /// ln(2), and log10 is that divided by ln(10).
    /// </para>
    /// </summary>
    public static decimal Log10(decimal value)
    {
        if (value <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        return NaturalLog(value) / Ln10;
    }

    private static decimal NaturalLog(decimal value)
    {
        int twos = 0;
        decimal mantissa = value;
        while (mantissa >= 2m)
        {
            mantissa /= 2m;
            twos++;
        }

        while (mantissa < 1m)
        {
            mantissa *= 2m;
            twos--;
        }

        decimal z = (mantissa - 1m) / (mantissa + 1m);
        decimal zSquared = z * z;
        decimal term = z;
        decimal sum = z;
        for (int divisor = 3; divisor <= 199; divisor += 2)
        {
            term *= zSquared;
            decimal added = term / divisor;
            if (added == 0m || Math.Abs(added) < 1e-28m)
            {
                break;
            }

            sum += added;
        }

        return 2m * sum + twos * Ln2;
    }
}
