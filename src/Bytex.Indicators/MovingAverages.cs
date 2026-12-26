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

/// <summary>
/// Kaufman's Adaptive Moving Average (KAMA): a moving average whose smoothing constant is how much of the lookback
/// window's travel was progress rather than noise.
/// </summary>
/// <remarks>
/// <para>
/// The efficiency ratio divides the net change over the lookback by the sum of the absolute bar-to-bar changes over the
/// same window: 1 when price travelled one way the whole time, 0 when it ended where it began or never moved at all.
/// It interpolates between the fast and the slow EMA constant, the interpolation is squared into the smoothing
/// constant, and the average steps that share of the gap between its previous value and the new price.
/// </para>
/// <para>
/// The first value, at the <see cref="Period"/>-th input, is the mean of that first window (the seed), and the
/// indicator becomes initialized there. Every input after the seed is one adaptive step: at the
/// (<see cref="Period"/> + 1)-th input the window holds <see cref="Period"/> prices and <see cref="Period"/> changes,
/// which is what the ratio needs. A zero-length price path - a window that never moved - has efficiency 0 and so
/// takes the slow constant squared.
/// </para>
/// </remarks>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    /// <summary>The efficiency-ratio lookback this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    /// <summary>The EMA period the smoothing constant interpolates towards when efficiency is 1.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The EMA period the smoothing constant interpolates towards when efficiency is 0.</summary>
    public const int DefaultSlowPeriod = 30;

    private readonly decimal _fastConstant;
    private readonly decimal _slowConstant;
    private readonly RollingWindow _prices;
    private readonly RollingWindow _changes;
    private decimal _last;
    private int _count;

    public KaufmanAdaptiveMovingAverage(int period = DefaultPeriod, int fastPeriod = DefaultFastPeriod, int slowPeriod = DefaultSlowPeriod, PriceType priceType = PriceType.Last)
        : base($"KAMA({period},{fastPeriod},{slowPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        Period = period;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _fastConstant = 2m / (fastPeriod + 1m);
        _slowConstant = 2m / (slowPeriod + 1m);
        _prices = new RollingWindow(period + 1);
        _changes = new RollingWindow(period);
    }

    /// <summary>The efficiency-ratio lookback.</summary>
    public int Period { get; }

    /// <summary>The fast EMA period of the smoothing constant.</summary>
    public int FastPeriod { get; }

    /// <summary>The slow EMA period of the smoothing constant.</summary>
    public int SlowPeriod { get; }

    /// <summary>The adaptive average.</summary>
    public decimal Value { get; private set; }

    /// <summary>
    /// The efficiency ratio behind the latest value, from 0 to 1. It stays 0 until the first adaptive step after the
    /// seed, because the ratio needs <see cref="Period"/> changes and the seed's window only holds
    /// <see cref="Period"/> prices.
    /// </summary>
    public decimal EfficiencyRatio { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        if (HasInputs)
        {
            _changes.Add(Math.Abs(value - _last));
        }

        _last = value;
        _prices.Add(value);
        HasInputs = true;
        _count++;

        if (_count < Period)
        {
            return;
        }

        if (_count == Period)
        {
            // The seed is the mean of the first window; the first adaptive step needs one more price.
            Value = _prices.Sum / Period;
            IsInitialized = true;
            return;
        }

        decimal path = _changes.Sum;
        decimal efficiency = path == 0m ? 0m : Math.Abs(value - _prices[0]) / path;
        decimal smoothing = efficiency * (_fastConstant - _slowConstant) + _slowConstant;
        Value += smoothing * smoothing * (value - Value);
        EfficiencyRatio = efficiency;
    }

    public override void Reset()
    {
        base.Reset();
        _prices.Clear();
        _changes.Clear();
        _last = 0m;
        _count = 0;
        Value = 0m;
        EfficiencyRatio = 0m;
    }
}
