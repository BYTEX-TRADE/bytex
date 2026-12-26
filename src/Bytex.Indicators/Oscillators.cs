using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Relative strength index using Wilder's smoothing.
/// </summary>
public sealed class RelativeStrengthIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private decimal _avgGain;
    private decimal _avgLoss;
    private decimal _last;
    private int _count;

    public RelativeStrengthIndex(int period, PriceType priceType = PriceType.Last)
        : base($"RSI({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
    }

    public int Period => _period;

    /// <summary>Value in the range 0–100.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        if (!HasInputs)
        {
            _last = value;
            HasInputs = true;
            return;
        }

        decimal change = value - _last;
        decimal gain = Math.Max(change, 0m);
        decimal loss = Math.Max(-change, 0m);
        int count = _count + 1;
        decimal gains = _avgGain + (count <= _period ? gain : gain - _avgGain / _period);
        decimal losses = _avgLoss + (count <= _period ? loss : loss - _avgLoss / _period);

        // A flat seed is neutral. During a pause both existing weights decay together.
        if (change != 0m || count == 1 || _period == 1)
        {
            Value = DecimalMath.Share(gains, losses, difference: false) * Scales.Percent;
        }
        _last = value;
        _avgGain = gains;
        _avgLoss = losses;
        _count = count;
        IsInitialized = _count >= _period;
    }

    public override void Reset()
    {
        base.Reset();
        _avgGain = 0m;
        _avgLoss = 0m;
        _last = 0m;
        _count = 0;
        Value = 0m;
    }
}

/// <summary>
/// Moving average convergence/divergence.
/// </summary>
public sealed class MovingAverageConvergenceDivergence : Indicator
{
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private readonly ExponentialMovingAverage _signal;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultFastPeriod = 12;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultSlowPeriod = 26;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultSignalPeriod = 9;

    public MovingAverageConvergenceDivergence(int fastPeriod = DefaultFastPeriod, int slowPeriod = DefaultSlowPeriod, int signalPeriod = DefaultSignalPeriod, PriceType priceType = PriceType.Last)
        : base($"MACD({fastPeriod},{slowPeriod},{signalPeriod})", priceType)
    {
        _fast = new ExponentialMovingAverage(fastPeriod);
        _slow = new ExponentialMovingAverage(slowPeriod);
        _signal = new ExponentialMovingAverage(signalPeriod);
    }

    public decimal Value { get; private set; }

    public decimal Signal { get; private set; }

    public decimal Histogram => Value - Signal;

    public override void UpdateRaw(decimal value)
    {
        decimal fast = _fast.Preview(value);
        decimal slow = _slow.Preview(value);
        decimal next = fast - slow;
        decimal signal = _signal.Preview(next);
        _fast.Commit(fast);
        _slow.Commit(slow);
        _signal.Commit(signal);
        Value = next;
        Signal = signal;
        HasInputs = true;
        IsInitialized = _fast.IsInitialized && _slow.IsInitialized && _signal.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _fast.Reset();
        _slow.Reset();
        _signal.Reset();
        Value = 0m;
        Signal = 0m;
    }
}

/// <summary>
/// Rate of change as a percentage over the period.
/// </summary>
public sealed class RateOfChange : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    private readonly RollingWindow _window;

    public RateOfChange(int period, PriceType priceType = PriceType.Last)
        : base($"ROC({period})", priceType)
    {
        // Over no bars a price is compared with itself, which reads as a rate of change of zero for ever.
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _window = new RollingWindow(period + 1);
    }

    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        var window = _window.Prepare(value);
        bool ready = window.IsFull && window[0] != 0m;
        Value = ready ? (value - window[0]) / window[0] * Scales.Percent : 0m;
        window.Commit();
        HasInputs = true;
        IsInitialized = ready;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        Value = 0m;
    }
}

/// <summary>
/// Stochastic oscillator (%K and %D).
/// </summary>
public sealed class Stochastics : Indicator
{
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private readonly SimpleMovingAverage _d;

    /// <summary>%K when the window is flat: the close is neither at a high nor at a low, so it reads as the middle.</summary>
    private const decimal NeutralValue = 50m;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultKPeriod = 14;

    /// <summary>The periods this indicator is conventionally used with.</summary>
    public const int DefaultDPeriod = 3;

    public Stochastics(int kPeriod = DefaultKPeriod, int dPeriod = DefaultDPeriod)
        : base($"STOCH({kPeriod},{dPeriod})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(kPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(dPeriod, 1);
        _highs = new RollingWindow(kPeriod);
        _lows = new RollingWindow(kPeriod);
        _d = new SimpleMovingAverage(dPeriod);
    }

    public decimal ValueK { get; private set; }

    public decimal ValueD { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        var highs = _highs.Prepare(high);
        var lows = _lows.Prepare(low);
        decimal highest = highs.Max();
        decimal lowest = lows.Min();
        decimal range = highest - lowest;
        decimal k = range == 0m ? NeutralValue : (close - lowest) / range * Scales.Percent;
        if (highs.IsFull)
        {
            _d.UpdateRaw(k);
            ValueD = _d.Value;
        }

        highs.Commit();
        lows.Commit();
        ValueK = k;
        HasInputs = true;
        IsInitialized = _d.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        _d.Reset();
        ValueK = 0m;
        ValueD = 0m;
    }
}

/// <summary>
/// On-balance volume.
/// </summary>
public sealed class OnBalanceVolume : Indicator
{
    private decimal _lastClose;

    public OnBalanceVolume()
        : base("OBV")
    {
    }

    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        if (HasInputs)
        {
            if (bar.Close.Value > _lastClose)
            {
                Value += bar.Volume.Value;
            }
            else if (bar.Close.Value < _lastClose)
            {
                Value -= bar.Volume.Value;
            }
        }

        _lastClose = bar.Close.Value;
        HasInputs = true;
        IsInitialized = true;
    }

    public override void Update(TradeTick tick)
    {
        if (HasInputs)
        {
            if (tick.Price.Value > _lastClose)
            {
                Value += tick.Size.Value;
            }
            else if (tick.Price.Value < _lastClose)
            {
                Value -= tick.Size.Value;
            }
        }

        _lastClose = tick.Price.Value;
        HasInputs = true;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value)
    {
        _lastClose = value;
        HasInputs = true;
    }

    public override void Reset()
    {
        base.Reset();
        _lastClose = 0m;
        Value = 0m;
    }
}

/// <summary>
/// True strength index: double-smoothed momentum divided by double-smoothed absolute momentum, expressed as a
/// percentage between -100 and 100.
/// </summary>
public sealed class TrueStrengthIndex : Indicator
{
    /// <summary>The longer smoothing period conventionally used for TSI.</summary>
    public const int DefaultLongPeriod = 25;

    /// <summary>The shorter smoothing period conventionally used for TSI.</summary>
    public const int DefaultShortPeriod = 13;

    private const decimal ScaleStep = 1e28m;
    private const decimal ScaleThreshold = 1e-4m;

    private readonly decimal _longAlpha;
    private readonly decimal _shortAlpha;
    private readonly int _warmupChanges;
    private int _changes;
    private int _scaleSteps;
    private decimal _longMomentum;
    private decimal _longAbsoluteMomentum;
    private decimal _shortMomentum;
    private decimal _shortAbsoluteMomentum;
    private decimal _previous;

    public TrueStrengthIndex(int longPeriod = DefaultLongPeriod, int shortPeriod = DefaultShortPeriod, PriceType priceType = PriceType.Last)
        : base(string.Create(CultureInfo.InvariantCulture, $"TSI({longPeriod},{shortPeriod})"), priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(longPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(shortPeriod, 1);
        LongPeriod = longPeriod;
        ShortPeriod = shortPeriod;
        _longAlpha = 2m / (longPeriod + 1m);
        _shortAlpha = 2m / (shortPeriod + 1m);
        _warmupChanges = Math.Max(longPeriod, shortPeriod);
    }

    public int LongPeriod { get; }

    public int ShortPeriod { get; }

    /// <summary>Value between -100 and 100.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        if (!HasInputs)
        {
            _previous = value;
            HasInputs = true;
            return;
        }

        decimal momentum;
        try
        {
            momentum = value - _previous;
        }
        catch (OverflowException)
        {
            // Decimal has symmetric limits, so the absolute value of either bound is representable.
            momentum = value > _previous ? decimal.MaxValue : decimal.MinValue;
        }

        // Keep all four averages and the incoming change in the same units.
        // A nonzero decimal needs at most one scale step to reach unit magnitude.
        int scaleSteps = _scaleSteps;
        decimal peak = Math.Max(_longAbsoluteMomentum, _shortAbsoluteMomentum);

        if (momentum == 0m)
        {
            if (peak is > 0m and < ScaleThreshold)
            {
                scaleSteps++;
            }
        }
        else
        {
            scaleSteps = Math.Abs(momentum) < ScaleThreshold &&
                (_scaleSteps > 0 || peak < ScaleThreshold) ? 1 : 0;

            if (scaleSteps == 1)
            {
                momentum *= ScaleStep;
            }
        }

        // Both stages seed on the first change. Compute the entire step before advancing any state.
        decimal longMomentum = Smooth(Rescale(_longMomentum, scaleSteps), momentum, _longAlpha);
        decimal longAbsolute = Smooth(Rescale(_longAbsoluteMomentum, scaleSteps), Math.Abs(momentum), _longAlpha);
        decimal shortMomentum = Smooth(Rescale(_shortMomentum, scaleSteps), longMomentum, _shortAlpha);
        decimal shortAbsolute = Smooth(Rescale(_shortAbsoluteMomentum, scaleSteps), longAbsolute, _shortAlpha);
        int changes = _changes < _warmupChanges ? _changes + 1 : _changes;
        decimal nextValue = 0m;
        if (changes == _warmupChanges && shortAbsolute > 0m)
        {
            // Roundoff can put the signed average just outside its mathematical bounds.
            decimal ratio = Math.Clamp(shortMomentum, -shortAbsolute, shortAbsolute) / shortAbsolute;
            nextValue = Scales.Percent * ratio;
        }

        _scaleSteps = scaleSteps;
        _previous = value;
        _longMomentum = longMomentum;
        _longAbsoluteMomentum = longAbsolute;
        _shortMomentum = shortMomentum;
        _shortAbsoluteMomentum = shortAbsolute;
        _changes = changes;
        Value = nextValue;
        IsInitialized = changes == _warmupChanges;
    }

    private decimal Rescale(decimal value, int scaleSteps)
    {
        if (scaleSteps > _scaleSteps)
        {
            return value * ScaleStep;
        }

        for (int i = _scaleSteps; i > scaleSteps && value != 0m; i--)
        {
            value /= ScaleStep;
        }

        return value;
    }

    private decimal Smooth(decimal previous, decimal value, decimal alpha)
    {
        if (_changes == 0 || alpha == 1m)
        {
            return value;
        }

        // Near a decimal limit, two rounded products of the same sign can overflow
        // when added. For opposite signs it is the difference that can overflow.
        return Math.Sign(previous) == Math.Sign(value)
            ? previous + alpha * (value - previous)
            : alpha * value + (1m - alpha) * previous;
    }

    public override void Reset()
    {
        base.Reset();
        _changes = 0;
        _scaleSteps = 0;
        _longMomentum = 0m;
        _longAbsoluteMomentum = 0m;
        _shortMomentum = 0m;
        _shortAbsoluteMomentum = 0m;
        _previous = 0m;
        Value = 0m;
    }
}
