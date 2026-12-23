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
        _last = value;
        decimal gain = change > 0m ? change : 0m;
        decimal loss = change < 0m ? -change : 0m;
        _count++;

        if (_count <= _period)
        {
            // Store Wilder sums, avoiding the loss of sub-unit fractions on each seed input.
            _avgGain += gain;
            _avgLoss += loss;
        }
        else
        {
            _avgGain += gain - _avgGain / _period;
            _avgLoss += loss - _avgLoss / _period;
        }

        // Without a move both weights decay by the same factor. Re-dividing rounded tails introduces drift.
        if (change != 0m || _count == 1 || _period == 1)
        {
            Value = _avgLoss == 0m ? Scales.Percent : _avgGain / (_avgGain + _avgLoss) * Scales.Percent;
        }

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
        _fast.UpdateRaw(value);
        _slow.UpdateRaw(value);
        Value = _fast.Value - _slow.Value;
        _signal.UpdateRaw(Value);
        Signal = _signal.Value;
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
        _window.Add(value);
        HasInputs = true;
        IsInitialized = _window.IsFull && _window.Oldest != 0m;
        Value = IsInitialized ? (value - _window.Oldest) / _window.Oldest * Scales.Percent : 0m;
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
        _highs.Add(high);
        _lows.Add(low);
        HasInputs = true;
        decimal highest = _highs.Max();
        decimal lowest = _lows.Min();
        decimal range = highest - lowest;
        ValueK = range == 0m ? NeutralValue : (close - lowest) / range * Scales.Percent;
        if (_highs.IsFull)
        {
            // %D averages %K, and a %K measured over a window that has not filled yet is not one of its inputs.
            _d.UpdateRaw(ValueK);
            ValueD = _d.Value;
        }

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
/// Know Sure Thing (KST): Martin Pring's weighted sum of four SMA-smoothed Rate-of-Change series,
/// paired with an SMA signal line and histogram.
/// </summary>
public sealed class KnowSureThing : Indicator
{
    public const int DefaultRoc1Period = 10;
    public const int DefaultRoc2Period = 15;
    public const int DefaultRoc3Period = 20;
    public const int DefaultRoc4Period = 30;
    public const int DefaultSma1Period = 10;
    public const int DefaultSma2Period = 10;
    public const int DefaultSma3Period = 10;
    public const int DefaultSma4Period = 15;
    public const int DefaultSignalPeriod = 9;

    private readonly RateOfChange _roc1;
    private readonly RateOfChange _roc2;
    private readonly RateOfChange _roc3;
    private readonly RateOfChange _roc4;
    private readonly SimpleMovingAverage _sma1;
    private readonly SimpleMovingAverage _sma2;
    private readonly SimpleMovingAverage _sma3;
    private readonly SimpleMovingAverage _sma4;
    private readonly SimpleMovingAverage _signal;

    public KnowSureThing(
        int roc1 = DefaultRoc1Period,
        int roc2 = DefaultRoc2Period,
        int roc3 = DefaultRoc3Period,
        int roc4 = DefaultRoc4Period,
        int sma1 = DefaultSma1Period,
        int sma2 = DefaultSma2Period,
        int sma3 = DefaultSma3Period,
        int sma4 = DefaultSma4Period,
        int signalPeriod = DefaultSignalPeriod,
        PriceType priceType = PriceType.Last)
        : base($"KST({roc1},{roc2},{roc3},{roc4},{sma1},{sma2},{sma3},{sma4},{signalPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(roc1, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(roc2, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(roc3, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(roc4, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sma1, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sma2, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sma3, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(sma4, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(signalPeriod, 1);

        _roc1 = new RateOfChange(roc1, priceType);
        _roc2 = new RateOfChange(roc2, priceType);
        _roc3 = new RateOfChange(roc3, priceType);
        _roc4 = new RateOfChange(roc4, priceType);
        _sma1 = new SimpleMovingAverage(sma1);
        _sma2 = new SimpleMovingAverage(sma2);
        _sma3 = new SimpleMovingAverage(sma3);
        _sma4 = new SimpleMovingAverage(sma4);
        _signal = new SimpleMovingAverage(signalPeriod);
    }

    /// <summary>Weighted sum: 1*RCMA1 + 2*RCMA2 + 3*RCMA3 + 4*RCMA4.</summary>
    public decimal Value { get; private set; }

    /// <summary>SMA signal line of <see cref="Value"/>.</summary>
    public decimal Signal { get; private set; }

    /// <summary>Histogram: <see cref="Value"/> - <see cref="Signal"/>.</summary>
    public decimal Histogram => Value - Signal;

    public override void UpdateRaw(decimal value)
    {
        HasInputs = true;

        _roc1.UpdateRaw(value);
        _roc2.UpdateRaw(value);
        _roc3.UpdateRaw(value);
        _roc4.UpdateRaw(value);

        if (_roc1.IsInitialized) _sma1.UpdateRaw(_roc1.Value);
        if (_roc2.IsInitialized) _sma2.UpdateRaw(_roc2.Value);
        if (_roc3.IsInitialized) _sma3.UpdateRaw(_roc3.Value);
        if (_roc4.IsInitialized) _sma4.UpdateRaw(_roc4.Value);

        if (!_sma1.IsInitialized || !_sma2.IsInitialized || !_sma3.IsInitialized || !_sma4.IsInitialized)
        {
            return;
        }

        Value = _sma1.Value + (2m * _sma2.Value) + (3m * _sma3.Value) + (4m * _sma4.Value);
        _signal.UpdateRaw(Value);
        Signal = _signal.Value;
        IsInitialized = _signal.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _roc1.Reset();
        _roc2.Reset();
        _roc3.Reset();
        _roc4.Reset();
        _sma1.Reset();
        _sma2.Reset();
        _sma3.Reset();
        _sma4.Reset();
        _signal.Reset();
        Value = 0m;
        Signal = 0m;
    }
}
