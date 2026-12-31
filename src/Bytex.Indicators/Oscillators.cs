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
/// Stochastic RSI (Chande &amp; Kroll): applies the stochastic oscillator formula to Wilder's RSI
/// over a lookback window, followed by SMA smoothing for %K and %D.
/// </summary>
public sealed class StochasticRsi : Indicator
{
    /// <summary>The RSI period this indicator is conventionally used with.</summary>
    public const int DefaultRsiPeriod = 14;

    /// <summary>The stochastic lookback over RSI values this indicator is conventionally used with.</summary>
    public const int DefaultStochPeriod = 14;

    /// <summary>The %K smoothing period this indicator is conventionally used with.</summary>
    public const int DefaultKPeriod = 3;

    /// <summary>The %D smoothing period this indicator is conventionally used with.</summary>
    public const int DefaultDPeriod = 3;

    /// <summary>Raw StochRSI when the RSI window is flat: the current RSI is neither at a high nor at a low, so it reads as the midpoint.</summary>
    private const decimal NeutralValue = 50m;

    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _rsiWindow;
    private readonly SimpleMovingAverage _k;
    private readonly SimpleMovingAverage _d;

    public StochasticRsi(
        int rsiPeriod = DefaultRsiPeriod,
        int stochPeriod = DefaultStochPeriod,
        int kPeriod = DefaultKPeriod,
        int dPeriod = DefaultDPeriod,
        PriceType priceType = PriceType.Last)
        : base(FormattableString.Invariant($"STOCHRSI({rsiPeriod},{stochPeriod},{kPeriod},{dPeriod})"), priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(stochPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(kPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(dPeriod, 1);
        RsiPeriod = rsiPeriod;
        StochPeriod = stochPeriod;
        KPeriod = kPeriod;
        DPeriod = dPeriod;
        _rsi = new RelativeStrengthIndex(rsiPeriod, priceType);
        _rsiWindow = new RollingWindow(stochPeriod);
        _k = new SimpleMovingAverage(kPeriod);
        _d = new SimpleMovingAverage(dPeriod);
    }

    public int RsiPeriod { get; }

    public int StochPeriod { get; }

    public int KPeriod { get; }

    public int DPeriod { get; }

    /// <summary>Unsmoothed Stochastic RSI in the range 0–100.</summary>
    public decimal RawValue { get; private set; }

    /// <summary>Smoothed %K line in the range 0–100.</summary>
    public decimal ValueK { get; private set; }

    /// <summary>Smoothed %D signal line in the range 0–100.</summary>
    public decimal ValueD { get; private set; }

    /// <summary>Primary value (%K) in the range 0–100.</summary>
    public decimal Value => ValueK;

    public override void UpdateRaw(decimal value)
    {
        _rsi.UpdateRaw(value);
        HasInputs = true;

        if (!_rsi.IsInitialized)
        {
            return;
        }

        _rsiWindow.Add(_rsi.Value);
        if (!_rsiWindow.IsFull)
        {
            return;
        }

        decimal highest = _rsiWindow.Max();
        decimal lowest = _rsiWindow.Min();
        decimal range = highest - lowest;
        RawValue = range == 0m ? NeutralValue : (_rsi.Value - lowest) / range * Scales.Percent;

        _k.UpdateRaw(RawValue);
        ValueK = _k.Value;

        if (_k.IsInitialized)
        {
            _d.UpdateRaw(ValueK);
            ValueD = _d.Value;
        }

        IsInitialized = _d.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _rsiWindow.Clear();
        _k.Reset();
        _d.Reset();
        RawValue = 0m;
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
