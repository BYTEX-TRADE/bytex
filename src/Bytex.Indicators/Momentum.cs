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

/// <summary>
/// Ultimate oscillator: buying pressure as a share of true range, measured over three horizons at once and
/// weighted towards the shortest, from 0 to 100.
/// </summary>
/// <remarks>
/// <para>
/// One horizon can be fooled by where its window starts, which is the problem the three are there to solve: the
/// short average turns first, the long one remembers, and the 4-2-1 weighting says how much each counts. Buying
/// pressure is the close's distance from the lower of the bar's low and the previous close, and true range is the
/// distance between that floor and the higher of the bar's high and the previous close, so a gap counts in both
/// rather than vanishing between two bars.
/// </para>
/// <para>
/// It needs a bar's high and low and the close before it, so a single value, a quote or a trade is refused rather
/// than measured as a bar with no range. The first bar only seeds the previous close; the value is defined once
/// the longest horizon has filled.
/// </para>
/// </remarks>
public sealed class UltimateOscillator : Indicator
{
    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultShortPeriod = 7;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultMediumPeriod = 14;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultLongPeriod = 28;

    private readonly RollingWindow _shortPressure;
    private readonly RollingWindow _shortRange;
    private readonly RollingWindow _mediumPressure;
    private readonly RollingWindow _mediumRange;
    private readonly RollingWindow _longPressure;
    private readonly RollingWindow _longRange;
    private decimal _previousClose;
    private bool _hasPrevious;

    public UltimateOscillator(
        int shortPeriod = DefaultShortPeriod,
        int mediumPeriod = DefaultMediumPeriod,
        int longPeriod = DefaultLongPeriod)
        : base($"ULTOSC({shortPeriod},{mediumPeriod},{longPeriod})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(shortPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(mediumPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(longPeriod, 1);
        _shortPressure = new RollingWindow(shortPeriod);
        _shortRange = new RollingWindow(shortPeriod);
        _mediumPressure = new RollingWindow(mediumPeriod);
        _mediumRange = new RollingWindow(mediumPeriod);
        _longPressure = new RollingWindow(longPeriod);
        _longRange = new RollingWindow(longPeriod);
    }

    /// <summary>Value from 0 to 100.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        HasInputs = true;
        if (!_hasPrevious)
        {
            _previousClose = bar.Close.Value;
            _hasPrevious = true;
            return;
        }

        decimal floor = Math.Min(bar.Low.Value, _previousClose);
        decimal pressure = bar.Close.Value - floor;
        decimal range = Math.Max(bar.High.Value, _previousClose) - floor;
        _previousClose = bar.Close.Value;

        _shortPressure.Add(pressure);
        _shortRange.Add(range);
        _mediumPressure.Add(pressure);
        _mediumRange.Add(range);
        _longPressure.Add(pressure);
        _longRange.Add(range);

        if (!_shortPressure.IsFull || !_mediumPressure.IsFull || !_longPressure.IsFull)
        {
            return;
        }

        // The weights are the definition's, not a fourth parameter: the shortest horizon counts four times,
        // the middle twice and the longest once, over their sum of seven.
        Value = Scales.Percent
            * ((4m * Share(_shortPressure, _shortRange))
                + (2m * Share(_mediumPressure, _mediumRange))
                + Share(_longPressure, _longRange))
            / 7m;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("An ultimate oscillator is range against the previous close, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("An ultimate oscillator needs a bar's high and low, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("An ultimate oscillator is built from bars, whose range is the whole of the period's.");

    public override void Reset()
    {
        base.Reset();
        _shortPressure.Clear();
        _shortRange.Clear();
        _mediumPressure.Clear();
        _mediumRange.Clear();
        _longPressure.Clear();
        _longRange.Clear();
        _previousClose = 0m;
        _hasPrevious = false;
        Value = 0m;
    }

    private static decimal Share(RollingWindow pressure, RollingWindow range) =>
        // A horizon with no true range at all has no buying pressure to share out, so it reads as the middle
        // rather than as nobody buying: a price that has not moved is neither accumulated nor distributed.
        range.Sum == 0m ? 0.5m : pressure.Sum / range.Sum;
}
