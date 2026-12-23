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
/// Zero-lag exponential moving average (John Ehlers &amp; Ric Way, 1994).
///
/// <para>
/// Compensates for EMA lag by applying an exponential moving average of <c>period</c> to the
/// lag-adjusted price <c>price + (price - price[t - lag])</c>, where <c>lag = (period - 1) / 2</c>.
/// Waits until the lag window is full before seeding the inner EMA so <see cref="Indicator.IsInitialized"/>
/// flips on bar <c>lag + period</c>.
/// </para>
/// </summary>
public sealed class ZeroLagExponentialMovingAverage : MovingAverage
{
    private readonly RollingWindow _window;
    private readonly ExponentialMovingAverage _ema;

    public ZeroLagExponentialMovingAverage(int period, PriceType priceType = PriceType.Last)
        : base("ZLEMA", period, priceType)
    {
        Lag = (period - 1) / 2;
        _window = new RollingWindow(Lag + 1);
        _ema = new ExponentialMovingAverage(period);
    }

    /// <summary>Lookback offset <c>(Period - 1) / 2</c> used to cancel EMA phase lag.</summary>
    public int Lag { get; }

    /// <summary>Smoothing factor <c>2 / (Period + 1)</c> of the underlying EMA.</summary>
    public decimal Alpha => _ema.Alpha;

    public override void UpdateRaw(decimal value)
    {
        _window.Add(value);
        HasInputs = true;
        Count++;

        if (_window.IsFull)
        {
            // Written as value + (value - oldest) rather than 2 * value - oldest to avoid overflow on large prices.
            decimal adjusted = value + (value - _window.Oldest);
            _ema.UpdateRaw(adjusted);
            Value = _ema.Value;
        }

        IsInitialized = _ema.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        _ema.Reset();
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
