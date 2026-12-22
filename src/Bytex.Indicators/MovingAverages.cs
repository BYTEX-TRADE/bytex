using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

public abstract class MovingAverage : Indicator
{
    /// <summary>The period a moving average is conventionally used with when a caller names none.</summary>
    public const int DefaultPeriod = 20;

    protected MovingAverage(string name, int period, PriceType priceType)
        : base($"{name}({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
    }

    public int Period { get; }

    public decimal Value { get; protected set; }

    public int Count { get; protected set; }

    public override void Reset()
    {
        base.Reset();
        Value = 0m;
        Count = 0;
    }
}

public sealed class SimpleMovingAverage : MovingAverage
{
    private readonly RollingWindow _window;

    public SimpleMovingAverage(int period, PriceType priceType = PriceType.Last)
        : base("SMA", period, priceType)
    {
        _window = new RollingWindow(period);
    }

    public override void UpdateRaw(decimal value)
    {
        _window.Add(value);
        HasInputs = true;
        Count = _window.Count;
        Value = _window.Average;
        IsInitialized = _window.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
    }
}

public sealed class ExponentialMovingAverage : MovingAverage
{
    public ExponentialMovingAverage(int period, PriceType priceType = PriceType.Last)
        : base("EMA", period, priceType)
    {
        Alpha = 2m / (period + 1m);
    }

    public decimal Alpha { get; }

    public override void UpdateRaw(decimal value)
    {
        if (!HasInputs)
        {
            Value = value;
            HasInputs = true;
        }
        else if (value != Value)
        {
            Value = Alpha * value + (1m - Alpha) * Value;
        }

        Count++;
        IsInitialized = Count >= Period;
    }
}

public sealed class WeightedMovingAverage : MovingAverage
{
    private readonly RollingWindow _window;
    private WindowTotal _weighted;

    public WeightedMovingAverage(int period, PriceType priceType = PriceType.Last)
        : base("WMA", period, priceType)
    {
        _window = new RollingWindow(period);
    }

    public override void UpdateRaw(decimal value)
    {
        // On eviction every old sample loses one weight, including the oldest.
        int weight = _window.IsFull ? Period : _window.Count + 1;
        long denominator = weight * (weight + 1L) / 2;
        WindowTotal next = _weighted.Replace(_window.IsFull ? _window.Total : default, value, weight);
        decimal average = next.Divide(denominator);
        _window.Add(value);
        _weighted = next.Compact(average, denominator);
        HasInputs = true;
        Count = _window.Count;
        Value = average;
        IsInitialized = _window.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        _weighted = default;
    }
}

public sealed class DoubleExponentialMovingAverage : MovingAverage
{
    private readonly ExponentialMovingAverage _ema1;
    private readonly ExponentialMovingAverage _ema2;

    public DoubleExponentialMovingAverage(int period, PriceType priceType = PriceType.Last)
        : base("DEMA", period, priceType)
    {
        _ema1 = new ExponentialMovingAverage(period);
        _ema2 = new ExponentialMovingAverage(period);
    }

    public override void UpdateRaw(decimal value)
    {
        _ema1.UpdateRaw(value);
        _ema2.UpdateRaw(_ema1.Value);
        Value = _ema1.Value + (_ema1.Value - _ema2.Value);
        HasInputs = true;
        Count++;
        IsInitialized = _ema2.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _ema1.Reset();
        _ema2.Reset();
    }
}

public sealed class HullMovingAverage : MovingAverage
{
    private readonly WeightedMovingAverage _half;
    private readonly WeightedMovingAverage _full;
    private readonly WeightedMovingAverage _sqrt;

    public HullMovingAverage(int period, PriceType priceType = PriceType.Last)
        : base("HMA", period, priceType)
    {
        _half = new WeightedMovingAverage(Math.Max(1, period / 2));
        _full = new WeightedMovingAverage(period);
        _sqrt = new WeightedMovingAverage(Math.Max(1, (int)Math.Sqrt(period)));
    }

    public override void UpdateRaw(decimal value)
    {
        _half.UpdateRaw(value);
        _full.UpdateRaw(value);
        if (_full.IsInitialized)
        {
            // The composite 2 * WMA(N/2) - WMA(N) is only itself once both of those averages are over full windows;
            // smoothing the partial ones gave a value that read as initialized while it was still settling.
            _sqrt.UpdateRaw(2m * _half.Value - _full.Value);
            Value = _sqrt.Value;
        }

        HasInputs = true;
        Count++;
        IsInitialized = _sqrt.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _half.Reset();
        _full.Reset();
        _sqrt.Reset();
    }
}

/// <summary>
/// Kaufman's Adaptive Moving Average: an EMA whose smoothing constant follows the efficiency ratio,
/// the net move over the lookback divided by the path length travelled to get there.
///
/// <para>
/// The first KAMA is published on the (<see cref="Period"/> + 1)th input: the mean of the first window
/// seeds the recurrence one input earlier, but that seed is not yet a KAMA, so <see cref="Value"/>
/// holds it while <see cref="Indicator.IsInitialized"/> stays false. A window whose price did not move has
/// efficiency 0 - the slowest smoothing - and the ratio is clamped to 1.
/// </para>
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    /// <summary>The efficiency-ratio lookback this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    /// <summary>The fast EMA period this indicator is conventionally used with.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The slow EMA period this indicator is conventionally used with.</summary>
    public const int DefaultSlowPeriod = 30;

    private readonly RollingWindow _prices;
    private readonly RollingWindow _changes;
    private readonly decimal _fastest;
    private readonly decimal _slowest;

    /// <summary>
    /// Creates a KAMA. <paramref name="fastPeriod"/> and <paramref name="slowPeriod"/> are the endpoints of the
    /// interpolation; conventionally fast is the shorter one, but either order is well defined.
    /// </summary>
    public KaufmanAdaptiveMovingAverage(int period = DefaultPeriod, int fastPeriod = DefaultFastPeriod, int slowPeriod = DefaultSlowPeriod, PriceType priceType = PriceType.Last)
        : base($"KAMA({period},{fastPeriod},{slowPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        Period = period;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _fastest = 2m / (fastPeriod + 1m);
        _slowest = 2m / (slowPeriod + 1m);
        try
        {
            _prices = new RollingWindow(checked(period + 1));
        }
        catch (OverflowException)
        {
            // checked(period + 1) overflows for int.MaxValue; report it as the bad argument it is.
            throw new ArgumentOutOfRangeException(nameof(period), period, "The period is too large.");
        }

        _changes = new RollingWindow(period);
    }

    /// <summary>The efficiency-ratio lookback.</summary>
    public int Period { get; }

    /// <summary>The fast EMA period.</summary>
    public int FastPeriod { get; }

    /// <summary>The slow EMA period.</summary>
    public int SlowPeriod { get; }

    /// <summary>The current KAMA, or the seed while it is still warming up.</summary>
    public decimal Value { get; private set; }

    /// <summary>The number of inputs seen since the last reset.</summary>
    public int Count { get; private set; }

    /// <summary>The efficiency ratio of the last published bar, in [0, 1].</summary>
    public decimal EfficiencyRatio { get; private set; }

    /// <summary>
    /// The squared smoothing constant of the last published bar. After the first value it lies between the
    /// squared constants of the smaller and larger period (min/max, since either endpoint order is allowed);
    /// it is 0 while warming up.
    /// </summary>
    public decimal SmoothingConstant { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        if (_prices.Count > 0)
        {
            _changes.Add(Math.Abs(value - _prices.Latest));
        }

        _prices.Add(value);
        HasInputs = true;
        Count++;

        if (_prices.Count < Period + 1)
        {
            // The mean of the first full window seeds the recurrence; it is not a finished KAMA.
            if (_prices.Count == Period)
            {
                Value = _prices.Average;
            }

            return;
        }

        decimal path = _changes.Sum;
        decimal net = Math.Abs(value - _prices.Oldest);
        // Clamp: incremental decimal sums can round the path a hair below the net change.
        EfficiencyRatio = path == 0m ? 0m : Math.Min(net / path, 1m);
        decimal step = EfficiencyRatio * (_fastest - _slowest) + _slowest;
        SmoothingConstant = step * step;
        Value += SmoothingConstant * (value - Value);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _prices.Clear();
        _changes.Clear();
        Value = 0m;
        Count = 0;
        EfficiencyRatio = 0m;
        SmoothingConstant = 0m;
    }
}

/// <summary>
/// Volume-weighted average price, reset at the start of each day (UTC).
/// </summary>
public sealed class VolumeWeightedAveragePrice : Indicator
{
    private decimal _priceVolume;
    private decimal _volume;
    private DateOnly _day;

    public VolumeWeightedAveragePrice()
        : base("VWAP")
    {
    }

    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal typical = (bar.High.Value + bar.Low.Value + bar.Close.Value) / 3m;
        // A time candle's timestamp is its exclusive close. Tick and volume bars have event timestamps.
        DateTime time = bar.EventTime.ToDateTimeUtc();
        if (bar.CandleSeries.Spec.IsTimeAggregated && bar.EventTime.Value % Bytex.Core.Model.Primitives.UnixNanos.NanosPerDay == 0)
        {
            time = time.AddDays(-1);
        }

        UpdateRaw(typical, bar.Volume.Value, DateOnly.FromDateTime(time));
    }

    public override void Update(TradeTick tick) => UpdateRaw(tick.Price.Value, tick.Size.Value, DateOnly.FromDateTime(tick.EventTime.ToDateTimeUtc()));

    public override void Update(QuoteTick tick) => UpdateRaw(tick.Mid.Value, (tick.BidSize.Value + tick.AskSize.Value) / 2m, DateOnly.FromDateTime(tick.EventTime.ToDateTimeUtc()));

    public override void UpdateRaw(decimal value) => UpdateRaw(value, 1m, _day);

    public void UpdateRaw(decimal price, decimal volume, DateOnly day)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(volume);
        if (day != _day)
        {
            _day = day;
            _priceVolume = 0m;
            _volume = 0m;
        }

        _priceVolume += price * volume;
        _volume += volume;
        Value = _volume == 0m ? price : _priceVolume / _volume;
        HasInputs = true;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _priceVolume = 0m;
        _volume = 0m;
        _day = default;
        Value = 0m;
    }
}
