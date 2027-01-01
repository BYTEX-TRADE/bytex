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
        Add(DecimalMath.Typical(bar));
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
        var next = _typical.PrepareForAverage(typicalPrice);
        if (!next.IsFull)
        {
            next.Commit();
            HasInputs = true;
            return;
        }

        decimal average = next.Average;
        WindowTotal distances = default;
        for (int i = 0; i < next.Count; i++)
        {
            distances = distances.Replace(default, Math.Abs(next[i] - average));
        }
        decimal deviation = distances.Divide(next.Count);

        // A window with no deviation at all has no scale to measure against, so the index is zero rather than infinite:
        // a price that has not moved is not far from its average.
        Value = deviation == 0m ? 0m : (typicalPrice - average) / deviation / Constant;
        next.Commit();
        HasInputs = true;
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
        decimal typical = DecimalMath.Typical(bar);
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
        var positive = _positive.Prepare(typical > _previousTypical ? flow : 0m);
        var negative = _negative.Prepare(typical < _previousTypical ? flow : 0m);
        positive.Commit();
        negative.Commit();
        _previousTypical = typical;

        if (!_positive.IsFull)
        {
            return;
        }

        Value = DecimalMath.Share(_positive.Sum, _negative.Sum, difference: false) * Scales.Percent;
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
/// Chaikin money flow: volume-weighted closing pressure over the period, from -1 to 1.
///
/// <para>
/// Each bar contributes its volume times its money flow multiplier, ((close - low) - (high - close)) / (high - low),
/// and the value is that signed total over the window's volume. A close at the high contributes its whole volume,
/// a close at the low gives it all away negative, and a flat bar contributes nothing signed - but its volume still
/// counts in the denominator, so a zero-range bar dilutes the reading rather than vanishing from it. A window
/// whose volume is zero traded nothing, so there is no pressure to weigh and it reads zero once the window is full.
/// </para>
///
/// <para>
/// It needs volume, so like the money flow index it takes bars and nothing else.
/// </para>
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
    public const int DefaultPeriod = 20;

    private readonly RollingWindow _moneyFlowVolume;
    private readonly RollingWindow _volume;

    public ChaikinMoneyFlow(int period = DefaultPeriod)
        : base($"CMF({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _moneyFlowVolume = new RollingWindow(period);
        _volume = new RollingWindow(period);
    }

    public int Period => _moneyFlowVolume.Capacity;

    /// <summary>Value from -1 to 1.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value, bar.Volume.Value);

    public void Update(decimal high, decimal low, decimal close, decimal volume)
    {
        decimal range = high - low;
        // (close - low) - (high - close) is 2 * close - high - low written so that a close near decimal.MaxValue
        // cannot overflow on the doubling.
        decimal moneyFlowVolume = range == 0m ? 0m : ((close - low) - (high - close)) / range * volume;
        var signed = _moneyFlowVolume.Prepare(moneyFlowVolume);
        var total = _volume.Prepare(volume);
        signed.Commit();
        total.Commit();
        HasInputs = true;

        if (!_volume.IsFull)
        {
            return;
        }

        decimal windowVolume = _volume.Sum;
        Value = windowVolume == 0m ? 0m : _moneyFlowVolume.Sum / windowVolume;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("A Chaikin money flow is price and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("A Chaikin money flow needs volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("A Chaikin money flow is built from bars, whose volume is the whole of the period's.");

    public override void Reset()
    {
        base.Reset();
        _moneyFlowVolume.Clear();
        _volume.Clear();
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
        var up = _up.Prepare(change > 0m ? change : 0m);
        var down = _down.Prepare(change < 0m ? -change : 0m);
        up.Commit();
        down.Commit();
        _previous = value;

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
