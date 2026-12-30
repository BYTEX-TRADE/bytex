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
/// Chaikin money flow: the volume that traded towards the highs of its bars less the volume that traded towards the
/// lows, as a share of all the volume in the window, from -1 to 1.
///
/// <para>
/// A close on the high counts the whole of a bar's volume as buying, a close on the low counts it as selling, and a close
/// in between counts the difference. A bar with no range says nothing about direction: it adds nothing to the money flow,
/// and its volume still counts in the total.
/// </para>
///
/// <para>
/// A full window in which nothing traded has no share to report. <see cref="Value"/> is then zero and
/// <see cref="Indicator.IsInitialized"/> is false until a bar with volume arrives, so that an absence of trading is not
/// read as buying and selling in balance.
/// </para>
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 20;

    /// <summary>One, at the finest scale a decimal can hold.</summary>
    private const decimal One = 1e28m;

    // Whole numbers, so a bar takes out of the sums exactly what it put in and no total is too large to hold. Volume is in
    // units of 1e-28. Money flow carries 28 more digits, which is what makes flow / volume the value in units of 1e-28.
    private readonly BigInteger[] _flows;
    private readonly BigInteger[] _volumes;
    private BigInteger _flow;
    private BigInteger _volume;
    private int _next;
    private int _count;

    public ChaikinMoneyFlow(int period = DefaultPeriod)
        : base($"CMF({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _flows = new BigInteger[period];
        _volumes = new BigInteger[period];
    }

    public int Period => _volumes.Length;

    /// <summary>Value from -1 to 1. Zero until the window is full.</summary>
    public decimal Value { get; private set; }

    /// <exception cref="ArgumentException">The close is outside the bar's own low and high. The bar is not counted.</exception>
    public override void Update(Bar bar)
    {
        // Also refuses a high below the low, which no close can lie between.
        if (bar.Close < bar.Low || bar.Close > bar.High)
        {
            throw new ArgumentException($"Chaikin money flow needs a close between the bar's low and high: {bar}.", nameof(bar));
        }

        BigInteger high = WindowTotal.Units(bar.High.Value);
        BigInteger low = WindowTotal.Units(bar.Low.Value);
        BigInteger close = WindowTotal.Units(bar.Close.Value);
        BigInteger volume = WindowTotal.Units(bar.Volume.Value);
        BigInteger flow = high == low ? BigInteger.Zero : (2 * close - high - low) * volume * (BigInteger)One / (high - low);

        // A slot not yet used holds zero, so a filling window needs no case of its own.
        _flow += flow - _flows[_next];
        _volume += volume - _volumes[_next];
        _flows[_next] = flow;
        _volumes[_next] = volume;
        _next = (_next + 1) % Period;
        _count = Math.Min(_count + 1, Period);

        HasInputs = true;
        IsInitialized = _count == Period && !_volume.IsZero;
        Value = IsInitialized ? Share(_flow, _volume) : 0m;
    }

    /// <summary>Flow over volume to the nearest 1e-28. The flow is never larger than the volume, so the result always fits.</summary>
    private static decimal Share(BigInteger flow, BigInteger volume)
    {
        BigInteger nearest = (2 * BigInteger.Abs(flow) + volume) / (2 * volume);
        return flow.Sign * ((decimal)nearest / One);
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Chaikin money flow reads a close against its bar's range and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Chaikin money flow needs volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Chaikin money flow is built from bars: a single trade has no range to close in.");

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_flows);
        Array.Clear(_volumes);
        _flow = BigInteger.Zero;
        _volume = BigInteger.Zero;
        _next = 0;
        _count = 0;
        Value = 0m;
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
