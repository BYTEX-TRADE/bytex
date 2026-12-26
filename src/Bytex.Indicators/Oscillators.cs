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
/// Unsmoothed Stochastic RSI (Chande &amp; Kroll, 1994): applies the stochastic range formula to initialized
/// Wilder RSI readings on a 0–100 scale, using separate RSI and rolling-range lookbacks.
///
/// <para>
/// Only initialized Wilder RSI readings enter the rolling range window, so the indicator initializes on input
/// <c>rsiPeriod + stochasticPeriod</c>. A flat RSI range (<c>highest == lowest</c>) reports the neutral midpoint
/// of 50 rather than dividing by zero. Sliding-window extrema are maintained in O(1) amortized time using bounded
/// monotonic ring deques with zero per-update allocations.
/// </para>
/// </summary>
public sealed class StochasticRelativeStrengthIndex : Indicator
{
    /// <summary>The RSI lookback this indicator is conventionally used with.</summary>
    public const int DefaultRsiPeriod = 14;

    /// <summary>The rolling-range lookback this indicator is conventionally used with.</summary>
    public const int DefaultStochasticPeriod = 14;

    /// <summary>Reported value when the rolling RSI range is flat (highest == lowest).</summary>
    private const decimal NeutralValue = 50m;

    private readonly RelativeStrengthIndex _rsi;
    private readonly int _stochasticPeriod;
    private readonly (long Index, decimal Value)[] _minDeque;
    private readonly (long Index, decimal Value)[] _maxDeque;
    private long _rsiCount;
    private int _minHead;
    private int _minCount;
    private int _maxHead;
    private int _maxCount;

    public StochasticRelativeStrengthIndex(
        int rsiPeriod = DefaultRsiPeriod,
        int stochasticPeriod = DefaultStochasticPeriod,
        PriceType priceType = PriceType.Last)
        : base($"STOCHRSI({rsiPeriod},{stochasticPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(stochasticPeriod, 1);
        _rsi = new RelativeStrengthIndex(rsiPeriod, priceType);
        _stochasticPeriod = stochasticPeriod;
        _minDeque = new (long Index, decimal Value)[stochasticPeriod];
        _maxDeque = new (long Index, decimal Value)[stochasticPeriod];
    }

    public int RsiPeriod => _rsi.Period;

    public int StochasticPeriod => _stochasticPeriod;

    /// <summary>Unsmoothed Stochastic RSI value in the range 0–100.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _rsi.UpdateRaw(value);
        HasInputs = true;
        if (!_rsi.IsInitialized)
        {
            return;
        }

        decimal rsi = _rsi.Value;
        long index = _rsiCount++;
        long minValidIndex = index - _stochasticPeriod + 1;
        int capacity = _stochasticPeriod;

        while (_minCount > 0 && _minDeque[_minHead].Index < minValidIndex)
        {
            if (++_minHead == capacity)
            {
                _minHead = 0;
            }

            _minCount--;
        }

        while (_minCount > 0)
        {
            int back = _minHead + _minCount - 1;
            if (back >= capacity)
            {
                back -= capacity;
            }

            if (_minDeque[back].Value < rsi)
            {
                break;
            }

            _minCount--;
        }

        int minInsert = _minHead + _minCount;
        if (minInsert >= capacity)
        {
            minInsert -= capacity;
        }

        _minDeque[minInsert] = (index, rsi);
        _minCount++;

        while (_maxCount > 0 && _maxDeque[_maxHead].Index < minValidIndex)
        {
            if (++_maxHead == capacity)
            {
                _maxHead = 0;
            }

            _maxCount--;
        }

        while (_maxCount > 0)
        {
            int back = _maxHead + _maxCount - 1;
            if (back >= capacity)
            {
                back -= capacity;
            }

            if (_maxDeque[back].Value > rsi)
            {
                break;
            }

            _maxCount--;
        }

        int maxInsert = _maxHead + _maxCount;
        if (maxInsert >= capacity)
        {
            maxInsert -= capacity;
        }

        _maxDeque[maxInsert] = (index, rsi);
        _maxCount++;

        if (_rsiCount < _stochasticPeriod)
        {
            return;
        }

        decimal lowest = _minDeque[_minHead].Value;
        decimal highest = _maxDeque[_maxHead].Value;
        decimal range = highest - lowest;
        // Scale before dividing so the single division keeps full 28-digit decimal precision without overflow (0 <= rsi - lowest <= 100).
        Value = range == 0m
            ? NeutralValue
            : Math.Clamp((rsi - lowest) * Scales.Percent / range, 0m, Scales.Percent);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _rsiCount = 0;
        _minHead = 0;
        _minCount = 0;
        _maxHead = 0;
        _maxCount = 0;
        Array.Clear(_minDeque);
        Array.Clear(_maxDeque);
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
