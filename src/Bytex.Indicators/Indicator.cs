using System.Numerics;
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

// Retain the low digits of an inexact intermediate until the large sample leaves.
// Each update still does a fixed amount of work, independent of the window length.
internal readonly struct WindowTotal
{
    private readonly decimal _value;
    private readonly BigInteger? _exact;

    internal WindowTotal(decimal value) => _value = value;

    private WindowTotal(BigInteger exact) => _exact = exact;

    internal WindowTotal Replace(WindowTotal remove, decimal value, int weight = 1)
    {
        if (_exact is null && remove._exact is null)
        {
            try
            {
                decimal retained = _value - remove._value;
                decimal added = weight == 1 ? value : weight * value;
                decimal next = retained + added;
                if (retained.Scale >= Math.Max(_value.Scale, remove._value.Scale) &&
                    added.Scale >= value.Scale && next.Scale >= Math.Max(retained.Scale, added.Scale))
                {
                    return new WindowTotal(next);
                }
            }
            catch (OverflowException)
            {
                // A later addition or the weight divisor can still make the result representable.
            }
        }

        return new WindowTotal((_exact ?? Units(_value)) - (remove._exact ?? Units(remove._value)) + weight * Units(value));
    }

    private static BigInteger Units(decimal value)
    {
        decimal whole = decimal.Truncate(value);
        return (BigInteger)whole * (BigInteger)1e28m + (BigInteger)((value - whole) * 1e28m);
    }

    internal decimal Divide(long divisor)
    {
        if (_exact is not { } exact)
        {
            return divisor == 1 ? _value : _value / divisor;
        }

        // Divide just once at the finest representable scale, rounding ties to even.
        BigInteger amount = BigInteger.Abs(exact);
        BigInteger denominator = divisor;
        for (int scale = 28; scale >= 0; scale--, denominator *= 10)
        {
            BigInteger n = BigInteger.DivRem(amount, denominator, out BigInteger rest);
            int half = (2 * rest).CompareTo(denominator);
            if (half > 0 || (half == 0 && !n.IsEven)) { n++; }
            if (n <= (BigInteger)decimal.MaxValue)
            {
                return new decimal(unchecked((int)(uint)(n & uint.MaxValue)), unchecked((int)(uint)((n >> 32) & uint.MaxValue)),
                    unchecked((int)(uint)(n >> 64)), exact.Sign < 0, (byte)scale);
            }
        }

        throw new OverflowException("The window total cannot be represented as a decimal.");
    }

    internal WindowTotal Compact(decimal result, long divisor = 1)
    {
        if (_exact is not { } exact || (divisor != 1 && Math.Abs(result) >= decimal.MaxValue / divisor))
        {
            return this;
        }

        decimal numerator = result * divisor;
        return Units(numerator) == exact ? new WindowTotal(numerator) : this;
    }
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

    internal WindowTotal Total { get; private set; }

    public void Add(decimal value)
    {
        // Compute before committing, including the final representability check.
        decimal evicted = IsFull ? _buffer[_head] : 0m;
        WindowTotal next = Total.Replace(new WindowTotal(evicted), value);
        decimal sum = next.Divide(1);
        if (!IsFull)
        {
            Count++;
        }

        _buffer[_head] = value;
        Sum = sum;
        Total = next.Compact(sum);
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
        decimal max = Oldest;
        for (int i = 0; i < Count; i++)
        {
            max = Math.Max(max, this[i]);
        }

        return max;
    }

    public decimal Min()
    {
        decimal min = Oldest;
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

        decimal origin = Min();
        decimal scale = Max() - origin;
        if (scale == 0m)
        {
            return 0m;
        }

        // Keep ordinary spreads at their original precision. A power of ten shifts decimal
        // places exactly and avoids introducing rounding just to undo it after taking the root.
        decimal range = scale;
        scale = 1m;
        while (range / scale > 1e8m)
        {
            scale *= 10m;
        }

        while (range / scale < 1m)
        {
            scale /= 10m;
        }

        decimal mean = 0m;
        for (int i = 0; i < Count; i++)
        {
            mean += (this[i] - origin) / scale;
        }

        mean /= Count;
        decimal variance = 0m;
        for (int i = 0; i < Count; i++)
        {
            decimal d = (this[i] - origin) / scale - mean;
            variance += d * d;
        }

        return scale * DecimalMath.Sqrt(variance / Count);
    }

    public void Clear()
    {
        Count = 0;
        _head = 0;
        Sum = 0m;
        Total = default;
        Array.Clear(_buffer);
    }
}

public static class DecimalMath
{
    // Each side is non-negative. When both fit separately, scale before adding
    // only if their sum is too large to represent.
    internal static decimal Share(decimal positive, decimal negative, bool difference)
    {
        if (positive > decimal.MaxValue - negative)
        {
            positive /= 10m;
            negative /= 10m;
        }

        decimal total = positive + negative;
        return total == 0m ? (difference ? 0m : 0.5m)
            : (difference ? positive - negative : positive) / total;
    }

    /// <summary>
    /// Base-10 logarithm at decimal precision, for the indicators defined with one. A double result would
    /// show up in the 16th digit of everything built on it, the same reason <see cref="Sqrt"/> is not one.
    /// </summary>
    public static decimal Log10(decimal value)
    {
        if (value <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        // Split off the power of ten, which is exact, and take the logarithm of what is left in [1, 10).
        int exponent = 0;
        decimal mantissa = value;
        while (mantissa >= 10m)
        {
            mantissa /= 10m;
            exponent++;
        }

        while (mantissa < 1m)
        {
            mantissa *= 10m;
            exponent--;
        }

        // Five square roots bring the mantissa below 1.075, where the atanh series for its logarithm
        // converges in a handful of terms; the roots are paid back as a factor of 32.
        decimal root = mantissa;
        for (int i = 0; i < 5; i++)
        {
            root = Sqrt(root);
        }

        decimal z = (root - 1m) / (root + 1m);
        decimal zSquared = z * z;
        decimal term = z;
        decimal sum = 0m;
        for (int k = 1; k <= 21; k += 2)
        {
            sum += term / k;
            term *= zSquared;
        }

        const decimal Ln10 = 2.3025850929940456840179914547m;
        return exponent + 64m * sum / Ln10;
    }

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
}
