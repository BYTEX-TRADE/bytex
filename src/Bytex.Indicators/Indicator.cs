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

    public decimal Sum => Total.Divide(1);

    internal WindowTotal Total { get; private set; }

    public void Add(decimal value) => Prepare(value).Commit();

    // A composite indicator can inspect all of its next windows before publishing
    // any of them. Keep one incoming sample per window, without copying its history.
    internal Pending Prepare(decimal value) => new(this, value, requireSum: true);

    // CCI only needs the average. Its private window may hold a wider numerator
    // while the public Add operation still rejects unrepresentable sums.
    internal Pending PrepareForAverage(decimal value) => new(this, value, requireSum: false);

    internal readonly struct Pending
    {
        private readonly RollingWindow _owner;
        private readonly decimal _incoming;
        private readonly WindowTotal _total;

        internal Pending(RollingWindow owner, decimal value, bool requireSum)
        {
            _owner = owner;
            _incoming = value;
            WindowTotal next = owner.Total.Replace(new WindowTotal(owner.IsFull ? owner.Oldest : 0m), value);
            _total = requireSum ? next.Compact(next.Divide(1)) : next;
        }

        internal int Count => _owner.IsFull ? _owner.Count : _owner.Count + 1;
        internal bool IsFull => Count == _owner.Capacity;
        internal decimal Average => _total.Divide(Count);
        internal decimal this[int i] => i == Count - 1 ? _incoming : _owner[i + (_owner.IsFull ? 1 : 0)];

        internal decimal Max()
        {
            decimal max = _incoming;
            for (int i = 0; i < Count - 1; i++) { max = Math.Max(max, this[i]); }
            return max;
        }

        internal decimal Min()
        {
            decimal min = _incoming;
            for (int i = 0; i < Count - 1; i++) { min = Math.Min(min, this[i]); }
            return min;
        }

        internal void Commit()
        {
            _owner.Count = Count;
            _owner._buffer[_owner._head] = _incoming;
            _owner.Total = _total;
            _owner._head = (_owner._head + 1) % _owner.Capacity;
        }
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

    public decimal Average => Count == 0 ? 0m : Total.Divide(Count);

    public decimal StandardDeviation() => StandardDeviation(null);

    internal decimal StandardDeviation(Pending? pending)
    {
        int count = pending?.Count ?? Count;
        if (count == 0)
        {
            return 0m;
        }

        decimal origin = pending?.Min() ?? Min();
        decimal scale = (pending?.Max() ?? Max()) - origin;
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
        for (int i = 0; i < count; i++)
        {
            mean += ((pending?[i] ?? this[i]) - origin) / scale;
        }

        mean /= count;
        decimal variance = 0m;
        for (int i = 0; i < count; i++)
        {
            decimal d = ((pending?[i] ?? this[i]) - origin) / scale - mean;
            variance += d * d;
        }

        return scale * DecimalMath.Sqrt(variance / count);
    }

    public void Clear()
    {
        Count = 0;
        _head = 0;
        Total = default;
        Array.Clear(_buffer);
    }
}

public static class DecimalMath
{
    internal static decimal Midpoint(decimal a, decimal b) =>
        new WindowTotal(a).Replace(default, b).Divide(2);

    internal static decimal Typical(Bar bar) =>
        new WindowTotal(bar.High.Value).Replace(default, bar.Low.Value).Replace(default, bar.Close.Value).Divide(3);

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
