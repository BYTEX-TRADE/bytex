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
/// Schaff trend cycle: a stochastic of the MACD line, smoothed, then a second
/// stochastic of that smoothed line, smoothed again. The result reads 0–100,
/// where a rising reading means the MACD line is climbing through its own
/// recent range. It is a cycle oscillator, not a trend filter: it saturates
/// at both ends of a sustained move by construction.
/// </summary>
/// <remarks>
/// The MACD line only enters the first stochastic window once both EMAs are
/// initialized, so no value is reported from averages that are still settling.
/// A flat stochastic window (the MACD line, or its smoothed form, unchanged
/// over the whole cycle) carries the previous reading, or the neutral 50
/// before the first one, instead of dividing by a zero range. Flatness is an
/// exact decimal comparison, matching <see cref="Stochastics"/>.
/// </remarks>
/// <remarks>
/// The first smoothing average enters the second stochastic window from its
/// first value, the way MACD feeds its signal line; only the final smoothing
/// average gates <see cref="Indicator.IsInitialized"/>. Equal fast and slow
/// periods make the MACD line identically zero, so the reading stays at the
/// neutral 50; the conventional pairing has the fast period below the slow.
/// </remarks>
public sealed class SchaffTrendCycle : Indicator
{
    /// <summary>The cycle length this indicator is conventionally used with.</summary>
    public const int DefaultCyclePeriod = 10;

    /// <summary>The fast EMA period this indicator is conventionally used with.</summary>
    public const int DefaultFastPeriod = 23;

    /// <summary>The slow EMA period this indicator is conventionally used with.</summary>
    public const int DefaultSlowPeriod = 50;

    /// <summary>
    /// The smoothing period applied after each stochastic. A period of 3 gives
    /// an EMA alpha of 0.5, the smoothing factor of the original definition.
    /// </summary>
    public const int DefaultSmoothingPeriod = 3;

    private const decimal NeutralValue = 50m;

    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private readonly RollingWindow _macdWindow;
    private readonly ExponentialMovingAverage _firstSmoothing;
    private readonly RollingWindow _smoothedWindow;
    private readonly ExponentialMovingAverage _secondSmoothing;
    private decimal _firstStochastic = NeutralValue;
    private decimal _secondStochastic = NeutralValue;

    public SchaffTrendCycle(
        int cyclePeriod = DefaultCyclePeriod,
        int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod,
        int smoothingPeriod = DefaultSmoothingPeriod,
        PriceType priceType = PriceType.Last)
        : base($"STC({cyclePeriod},{fastPeriod},{slowPeriod},{smoothingPeriod})", priceType)
    {
        // A one-bar cycle window is always flat, so the reading could never leave 50.
        ArgumentOutOfRangeException.ThrowIfLessThan(cyclePeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(smoothingPeriod, 1);
        CyclePeriod = cyclePeriod;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        SmoothingPeriod = smoothingPeriod;
        _fast = new ExponentialMovingAverage(fastPeriod);
        _slow = new ExponentialMovingAverage(slowPeriod);
        _macdWindow = new RollingWindow(cyclePeriod);
        _firstSmoothing = new ExponentialMovingAverage(smoothingPeriod);
        _smoothedWindow = new RollingWindow(cyclePeriod);
        _secondSmoothing = new ExponentialMovingAverage(smoothingPeriod);
    }

    public int CyclePeriod { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    public int SmoothingPeriod { get; }

    /// <summary>Value in the range 0–100.</summary>
    public decimal Value { get; private set; }

    /// <summary>The MACD line the cycle is measured on: fast EMA minus slow EMA.</summary>
    public decimal Macd { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _fast.UpdateRaw(value);
        _slow.UpdateRaw(value);
        HasInputs = true;
        Macd = _fast.Value - _slow.Value;
        if (!_fast.IsInitialized || !_slow.IsInitialized)
        {
            return;
        }

        _macdWindow.Add(Macd);
        if (!_macdWindow.IsFull)
        {
            return;
        }

        _firstStochastic = Stochastic(_macdWindow, Macd, _firstStochastic);
        _firstSmoothing.UpdateRaw(_firstStochastic);
        _smoothedWindow.Add(_firstSmoothing.Value);
        if (!_smoothedWindow.IsFull)
        {
            return;
        }

        _secondStochastic = Stochastic(_smoothedWindow, _firstSmoothing.Value, _secondStochastic);
        _secondSmoothing.UpdateRaw(_secondStochastic);
        Value = _secondSmoothing.Value;
        IsInitialized = _secondSmoothing.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _fast.Reset();
        _slow.Reset();
        _macdWindow.Clear();
        _firstSmoothing.Reset();
        _smoothedWindow.Clear();
        _secondSmoothing.Reset();
        _firstStochastic = NeutralValue;
        _secondStochastic = NeutralValue;
        Value = 0m;
        Macd = 0m;
    }

    private static decimal Stochastic(RollingWindow window, decimal current, decimal previous)
    {
        decimal highest = window.Max();
        decimal lowest = window.Min();
        decimal range = highest - lowest;
        return range == 0m ? previous : (current - lowest) / range * Scales.Percent;
    }
}
