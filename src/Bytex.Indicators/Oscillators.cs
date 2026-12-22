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
/// Elder Ray: how far buyers pushed the high, and sellers the low, from the consensus value.
///
/// <para>
/// Bull power is the bar's high minus an exponential moving average of the close, and bear power is the
/// low minus the same average. The average is the value both sides are measured against, so it is
/// reported too rather than left for a caller to recompute - and to recompute slightly differently.
/// </para>
///
/// <para>
/// It needs a bar's high and low, which is why a single value, a quote and a trade are refused: each of
/// those carries one price, and measuring that price against its own average would report a bull and a
/// bear power that are the same number, which is not a measurement of either side.
/// </para>
/// </summary>
public sealed class ElderRay : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 13;

    private readonly ExponentialMovingAverage _ema;

    public ElderRay(int period = DefaultPeriod)
        : base($"ELDERRAY({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _ema = new ExponentialMovingAverage(period);
    }

    public int Period => _ema.Period;

    /// <summary>The exponential moving average of the close both powers are measured against.</summary>
    public decimal Ema => _ema.Value;

    /// <summary>High minus the average: positive while buyers can push price above consensus.</summary>
    public decimal BullPower { get; private set; }

    /// <summary>Low minus the average: negative while sellers can push price below consensus.</summary>
    public decimal BearPower { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public void Update(decimal high, decimal low, decimal close)
    {
        _ema.UpdateRaw(close);
        BullPower = high - _ema.Value;
        BearPower = low - _ema.Value;
        HasInputs = true;

        // The average is seeded with the first close, so before it has seen a full period the powers are
        // measured against a value still settling towards the one the definition means.
        IsInitialized = _ema.IsInitialized;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("An Elder Ray is built from the high, low and close of a bar, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) => throw new NotSupportedException("An Elder Ray needs bars.");

    public override void Update(TradeTick tick) => throw new NotSupportedException("An Elder Ray needs bars.");

    public override void Reset()
    {
        base.Reset();
        _ema.Reset();
        BullPower = 0m;
        BearPower = 0m;
    }
}
