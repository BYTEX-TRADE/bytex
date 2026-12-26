using System.Globalization;
using System.Numerics;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Commodity channel index: how far the typical price is from its average, in mean deviations (R7.8).
///
/// <para>
/// The 0.015 is not a parameter of anything; it is the constant the index was defined with, chosen so that most values
/// land between -100 and 100. It is named here rather than written into the arithmetic so that nobody reads it as a
/// coincidence.
/// </para>
/// </summary>
public sealed class CommodityChannelIndex : Indicator
{
    public const int DefaultPeriod = 20;

    /// <summary>The constant the index is defined with, which scales mean deviations into its familiar range.</summary>
    public const decimal Constant = 0.015m;

    private readonly RollingWindow _typical;

    public CommodityChannelIndex(int period = DefaultPeriod)
        : base($"CCI({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _typical = new RollingWindow(period);
    }

    public int Period => _typical.Capacity;

    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        Add((bar.High.Value + bar.Low.Value + bar.Close.Value) / 3m);
    }

    /// <summary>
    /// Feeds a single value as the typical price, for a caller with no bars. A quote or a trade has no range, so its
    /// price IS its typical price.
    /// </summary>
    public override void UpdateRaw(decimal value) => Add(value);

    public override void Reset()
    {
        base.Reset();
        _typical.Clear();
        Value = 0m;
    }

    private void Add(decimal typicalPrice)
    {
        _typical.Add(typicalPrice);
        HasInputs = true;
        if (!_typical.IsFull)
        {
            return;
        }

        // Subtract a common origin before summing. Identical rounded thirds
        // must have exactly zero deviation even when their sum rounds.
        decimal offset = 0m;
        for (int i = 0; i < _typical.Count; i++)
        {
            offset += _typical[i] - typicalPrice;
        }

        decimal average = typicalPrice + offset / _typical.Count;
        decimal deviation = 0m;
        for (int i = 0; i < _typical.Count; i++)
        {
            deviation += Math.Abs(_typical[i] - average);
        }

        deviation /= _typical.Count;

        // A window with no deviation at all has no scale to measure against, so the index is zero rather than infinite:
        // a price that has not moved is not far from its average.
        Value = deviation == 0m ? 0m : (typicalPrice - average) / deviation / Constant;
        IsInitialized = true;
    }
}

/// <summary>
/// Money flow index: the relative strength index applied to typical price times volume (R7.8).
///
/// <para>
/// It needs volume, which is why it takes bars and nothing else: a quote carries no volume, and feeding it one would
/// produce an index of a quantity nobody traded.
/// </para>
/// </summary>
public sealed class MoneyFlowIndex : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _positive;
    private readonly RollingWindow _negative;
    private decimal _previousTypical;
    private bool _hasPrevious;

    public MoneyFlowIndex(int period = DefaultPeriod)
        : base($"MFI({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _positive = new RollingWindow(period);
        _negative = new RollingWindow(period);
    }

    public int Period => _positive.Capacity;

    /// <summary>Value from 0 to 100.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal typical = (bar.High.Value + bar.Low.Value + bar.Close.Value) / 3m;
        decimal flow = Math.Abs(typical) * bar.Volume.Value;
        HasInputs = true;

        if (!_hasPrevious)
        {
            _previousTypical = typical;
            _hasPrevious = true;
            return;
        }

        // A typical price that did not move belongs to neither side, which is the definition rather than a convenience:
        // counting it as positive would read a flat market as buying.
        _positive.Add(typical > _previousTypical ? flow : 0m);
        _negative.Add(typical < _previousTypical ? flow : 0m);
        _previousTypical = typical;

        if (!_positive.IsFull)
        {
            return;
        }

        // Recompute from the active samples. Subtracting expired, rounded flows can
        // otherwise leave a residual on a side with no current activity.
        decimal positive = 0m;
        decimal negative = 0m;
        for (int i = 0; i < Period; i++)
        {
            positive += _positive[i];
            negative += _negative[i];
        }

        Value = DecimalMath.Share(positive, negative, difference: false) * Scales.Percent;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("A money flow index is price and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("A money flow index needs volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("A money flow index is built from bars, whose volume is the whole of the period's.");

    public override void Reset()
    {
        base.Reset();
        _positive.Clear();
        _negative.Clear();
        _previousTypical = 0m;
        _hasPrevious = false;
        Value = 0m;
    }
}

/// <summary>
/// Chaikin money flow: volume-weighted closing position within each bar's high-low range over a rolling window.
///
/// <para>
/// Each bar contributes <c>volume * ((close - low) - (high - close)) / (high - low)</c> to the signed numerator and
/// <c>volume</c> to the denominator. A flat bar (<c>high == low</c>) contributes zero signed flow while its volume
/// still enters the denominator; a window with zero total volume reports <c>0</c>. Like <see cref="MoneyFlowIndex"/>,
/// it requires bar range and volume and refuses single-price, quote, and trade inputs.
/// </para>
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
    public const int DefaultPeriod = 20;

    private const int GuardScale = 12;
    private const int MfvExtraScale = 28 + GuardScale;
    private static readonly BigInteger[] Pow10 = BuildPow10();
    private static readonly BigInteger DecimalMax = (BigInteger)decimal.MaxValue;

    private readonly BigInteger[] _mfvScaled;
    private readonly BigInteger[] _volumes;
    private BigInteger _sumMfvScaled;
    private BigInteger _sumVolume;
    private int _head;
    private int _count;

    public ChaikinMoneyFlow(int period = DefaultPeriod)
        : base(string.Create(CultureInfo.InvariantCulture, $"CMF({period})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _mfvScaled = new BigInteger[period];
        _volumes = new BigInteger[period];
    }

    public int Period => _mfvScaled.Length;

    /// <summary>Value from -1 to 1 for OHLCV bars whose close lies within the high-low range.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal highVal = bar.High.Value;
        decimal lowVal = bar.Low.Value;
        decimal closeVal = bar.Close.Value;
        decimal volumeVal = bar.Volume.Value;

        if (highVal < lowVal)
        {
            throw new ArgumentOutOfRangeException(nameof(bar), "Bar high cannot be less than bar low.");
        }

        if (volumeVal < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(bar), "Bar volume cannot be negative.");
        }

        // Compute the new entry and resulting window totals in exact BigInteger units before mutating any state:
        // scale 10^28 for volume and 10^68 (28 decimal + 12 guard fractional digits) for signed money-flow volume
        // prevents intermediate overflow on extreme magnitudes and eviction drift over long series.
        BigInteger high = ToUnits(highVal);
        BigInteger low = ToUnits(lowVal);
        BigInteger close = ToUnits(closeVal);
        BigInteger volume = ToUnits(volumeVal);
        BigInteger range = high - low;

        BigInteger mfvScaled;
        if (range.IsZero || volume.IsZero)
        {
            mfvScaled = BigInteger.Zero;
        }
        else
        {
            BigInteger numerator = (close - low) - (high - close);
            mfvScaled = DivideRoundHalfToEven(numerator * volume * Pow10[MfvExtraScale], range);
        }

        bool full = _count == _mfvScaled.Length;
        BigInteger nextSumMfv = _sumMfvScaled - (full ? _mfvScaled[_head] : BigInteger.Zero) + mfvScaled;
        BigInteger nextSumVol = _sumVolume - (full ? _volumes[_head] : BigInteger.Zero) + volume;
        int nextCount = full ? _count : _count + 1;

        decimal nextValue = Value;
        if (nextCount == _mfvScaled.Length)
        {
            nextValue = nextSumVol.IsZero ? 0m : DivideScaledToDecimal(nextSumMfv, nextSumVol);
        }

        _mfvScaled[_head] = mfvScaled;
        _volumes[_head] = volume;
        _head = (_head + 1) % _mfvScaled.Length;
        _count = nextCount;
        _sumMfvScaled = nextSumMfv;
        _sumVolume = nextSumVol;
        HasInputs = true;

        if (_count == _mfvScaled.Length)
        {
            Value = nextValue;
            IsInitialized = true;
        }
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Chaikin money flow needs high, low, close and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Chaikin money flow needs bar range and volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Chaikin money flow is built from bars, whose high, low and volume span the period.");

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_mfvScaled);
        Array.Clear(_volumes);
        _sumMfvScaled = BigInteger.Zero;
        _sumVolume = BigInteger.Zero;
        _head = 0;
        _count = 0;
        Value = 0m;
    }

    private static BigInteger[] BuildPow10()
    {
        BigInteger[] table = new BigInteger[MfvExtraScale + 1];
        table[0] = BigInteger.One;
        for (int i = 1; i < table.Length; i++)
        {
            table[i] = table[i - 1] * 10;
        }

        return table;
    }

    private static BigInteger ToUnits(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        BigInteger mantissa = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        int scale = (bits[3] >> 16) & 0x7F;
        BigInteger units = mantissa * Pow10[28 - scale];
        return (bits[3] & int.MinValue) != 0 ? -units : units;
    }

    private static BigInteger DivideRoundHalfToEven(BigInteger numerator, BigInteger positiveDenominator)
    {
        if (numerator.IsZero)
        {
            return BigInteger.Zero;
        }

        bool negative = numerator.Sign < 0;
        BigInteger abs = BigInteger.Abs(numerator);
        BigInteger quotient = BigInteger.DivRem(abs, positiveDenominator, out BigInteger remainder);
        int half = (remainder << 1).CompareTo(positiveDenominator);
        if (half > 0 || (half == 0 && !quotient.IsEven))
        {
            quotient++;
        }

        return negative ? -quotient : quotient;
    }

    private static decimal DivideScaledToDecimal(BigInteger scaledNumerator, BigInteger positiveDenominator)
    {
        if (scaledNumerator.IsZero)
        {
            return 0m;
        }

        bool negative = scaledNumerator.Sign < 0;
        BigInteger abs = BigInteger.Abs(scaledNumerator);
        BigInteger denominator = positiveDenominator * Pow10[GuardScale];

        for (int scale = 28; scale >= 0; scale--, denominator *= 10)
        {
            BigInteger n = BigInteger.DivRem(abs, denominator, out BigInteger remainder);
            int half = (remainder << 1).CompareTo(denominator);
            if (half > 0 || (half == 0 && !n.IsEven))
            {
                n++;
            }

            if (n <= DecimalMax)
            {
                int finalScale = scale;
                while (finalScale > 0 && (n % 10).IsZero)
                {
                    n /= 10;
                    finalScale--;
                }

                if (n.IsZero)
                {
                    return 0m;
                }

                return new decimal(
                    unchecked((int)(uint)(n & uint.MaxValue)),
                    unchecked((int)(uint)((n >> 32) & uint.MaxValue)),
                    unchecked((int)(uint)(n >> 64)),
                    negative,
                    (byte)finalScale);
            }
        }

        throw new OverflowException("Chaikin money flow value cannot be represented as a decimal.");
    }
}

/// <summary>
/// Chande momentum oscillator: what share of the period's movement went one way, from -100 to 100 (R7.8).
///
/// <para>
/// It is the relative strength index's arithmetic without the smoothing, which is the point of it: an unsmoothed
/// measure turns at the bar it turns on rather than several bars later.
/// </para>
/// </summary>
public sealed class ChandeMomentumOscillator : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _up;
    private readonly RollingWindow _down;
    private decimal _previous;
    private bool _hasPrevious;

    public ChandeMomentumOscillator(int period = DefaultPeriod, PriceType priceType = PriceType.Last)
        : base($"CMO({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _up = new RollingWindow(period);
        _down = new RollingWindow(period);
    }

    public int Period => _up.Capacity;

    /// <summary>Value from -100 to 100.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        HasInputs = true;
        if (!_hasPrevious)
        {
            _previous = value;
            _hasPrevious = true;
            return;
        }

        decimal change = value - _previous;
        _previous = value;
        _up.Add(change > 0m ? change : 0m);
        _down.Add(change < 0m ? -change : 0m);

        if (!_up.IsFull)
        {
            return;
        }

        Value = DecimalMath.Share(_up.Sum, _down.Sum, difference: true) * Scales.Percent;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _up.Clear();
        _down.Clear();
        _previous = 0m;
        _hasPrevious = false;
        Value = 0m;
    }
}
