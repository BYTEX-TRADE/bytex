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
/// John Ehlers' Fisher Transform. The normalized price is
/// <c>2 * (price - min) / (max - min) - 1</c>, or zero for a flat range; it is smoothed and clipped as
/// <c>x = clamp(0.33 * normalized + 0.67 * previousX, -0.999, 0.999)</c>. The transform is
/// <c>0.5 * ln((1 + x) / (1 - x)) + 0.5 * previousValue</c>. <see cref="Trigger"/> is the previous bar's Value.
/// </summary>
public sealed class FisherTransform : Indicator
{
    /// <summary>The conventional lookback used by Ehlers' Fisher Transform.</summary>
    public const int DefaultPeriod = 10;

    private const double InputWeight = 0.33d;
    private const double PreviousInputWeight = 0.67d;
    private const double FisherLimit = 0.999d;
    private const double FisherWeight = 0.5d;

    // Fisher only needs the range. RollingWindow also maintains a decimal sum, which can overflow for valid extreme
    // prices even though min/max themselves are representable.
    private readonly decimal[] _prices;
    private int _priceCount;
    private int _priceIndex;
    private double _previousNormalized;
    private double _previousFisher;

    public FisherTransform(int period = DefaultPeriod, PriceType priceType = PriceType.Last)
        : base(string.Create(CultureInfo.InvariantCulture, $"FISHER({period})"), priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _prices = new decimal[period];
    }

    public int Period { get; }

    /// <summary>The recursively smoothed Fisher value.</summary>
    public decimal Value { get; private set; }

    /// <summary>The previous bar's <see cref="Value"/>, useful as a signal line.</summary>
    public decimal Trigger { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _prices[_priceIndex] = value;
        _priceIndex = (_priceIndex + 1) % _prices.Length;
        _priceCount = Math.Min(_priceCount + 1, _prices.Length);
        HasInputs = true;
        Trigger = Value;

        GetRange(out decimal minimum, out decimal maximum);
        double normalized = Normalize(value, minimum, maximum);
        double smoothed = (InputWeight * normalized) + (PreviousInputWeight * _previousNormalized);
        if (!double.IsFinite(smoothed))
        {
            smoothed = 0d;
        }

        smoothed = Math.Clamp(smoothed, -FisherLimit, FisherLimit);
        double fisher = (FisherWeight * Math.Log((1d + smoothed) / (1d - smoothed))) + (FisherWeight * _previousFisher);
        if (!double.IsFinite(fisher))
        {
            fisher = 0d;
        }

        _previousNormalized = smoothed;
        _previousFisher = fisher;
        Value = ToDecimal(fisher);
        IsInitialized = _priceCount == _prices.Length;
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_prices, 0, _prices.Length);
        _priceCount = 0;
        _priceIndex = 0;
        _previousNormalized = 0d;
        _previousFisher = 0d;
        Value = 0m;
        Trigger = 0m;
    }

    private void GetRange(out decimal minimum, out decimal maximum)
    {
        minimum = _prices[0];
        maximum = minimum;
        for (int i = 1; i < _priceCount; i++)
        {
            minimum = Math.Min(minimum, _prices[i]);
            maximum = Math.Max(maximum, _prices[i]);
        }
    }

    private static double Normalize(decimal value, decimal minimum, decimal maximum)
    {
        if (minimum == maximum)
        {
            return 0d;
        }

        double position;
        if (minimum < 0m && maximum > 0m)
        {
            // The decimal range can overflow across zero. Double safely spans every decimal value.
            double min = (double)minimum;
            double range = (double)maximum - min;
            position = ((double)value - min) / range;
        }
        else
        {
            // Same-sign decimal differences are representable and retain small price changes at large magnitudes.
            decimal range = maximum - minimum;
            position = (double)((value - minimum) / range);
        }

        double normalized = (2d * position) - 1d;
        return double.IsFinite(normalized) ? Math.Clamp(normalized, -1d, 1d) : 0d;
    }

    private static decimal ToDecimal(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0m;
        }

        if (value >= (double)decimal.MaxValue)
        {
            return decimal.MaxValue;
        }

        if (value <= (double)decimal.MinValue)
        {
            return decimal.MinValue;
        }

        return (decimal)value;
    }
}
