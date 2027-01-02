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

    public override void UpdateRaw(decimal value) => Commit(Preview(value));

    internal decimal Preview(decimal value) =>
        !HasInputs || value == Value ? value : Alpha * value + (1m - Alpha) * Value;

    internal void Commit(decimal next)
    {
        Value = next;
        HasInputs = true;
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

    public override void UpdateRaw(decimal value) => Commit(Preview(value));

    internal readonly record struct Step(RollingWindow.Pending Window, WindowTotal Weighted, decimal Average);

    internal Step Preview(decimal value)
    {
        // On eviction every old sample loses one weight, including the oldest.
        int weight = _window.IsFull ? Period : _window.Count + 1;
        long denominator = weight * (weight + 1L) / 2;
        WindowTotal next = _weighted.Replace(_window.IsFull ? _window.Total : default, value, weight);
        decimal average = next.Divide(denominator);
        return new Step(_window.Prepare(value), next.Compact(average, denominator), average);
    }

    internal void Commit(Step step)
    {
        step.Window.Commit();
        _weighted = step.Weighted;
        HasInputs = true;
        Count = _window.Count;
        Value = step.Average;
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
        decimal first = _ema1.Preview(value);
        decimal second = _ema2.Preview(first);
        decimal next = first + (first - second);
        _ema1.Commit(first);
        _ema2.Commit(second);
        Value = next;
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
        var half = _half.Preview(value);
        var full = _full.Preview(value);
        if (full.Window.IsFull)
        {
            // The composite 2 * WMA(N/2) - WMA(N) is only itself once both of those averages are over full windows;
            // smoothing the partial ones gave a value that read as initialized while it was still settling.
            _sqrt.UpdateRaw(half.Average + (half.Average - full.Average));
            Value = _sqrt.Value;
        }
        _half.Commit(half);
        _full.Commit(full);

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
        decimal typical = DecimalMath.Typical(bar);
        // A time candle's timestamp is its exclusive close. Tick and volume bars have event timestamps.
        DateTime time = bar.EventTime.ToDateTimeUtc();
        if (bar.CandleSeries.Spec.IsTimeAggregated && !bar.TimestampOnOpen &&
            bar.EventTime.Value % Bytex.Core.Model.Primitives.UnixNanos.NanosPerDay == 0)
        {
            time = time.AddDays(-1);
        }

        UpdateRaw(typical, bar.Volume.Value, DateOnly.FromDateTime(time));
    }

    public override void Update(TradeTick tick) => UpdateRaw(tick.Price.Value, tick.Size.Value, DateOnly.FromDateTime(tick.EventTime.ToDateTimeUtc()));

    public override void Update(QuoteTick tick) => UpdateRaw(tick.Mid.Value, DecimalMath.Midpoint(tick.BidSize.Value, tick.AskSize.Value), DateOnly.FromDateTime(tick.EventTime.ToDateTimeUtc()));

    public override void UpdateRaw(decimal value) => UpdateRaw(value, 1m, _day);

    public void UpdateRaw(decimal price, decimal volume, DateOnly day)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(volume);
        decimal nextNotional = (day == _day ? _priceVolume : 0m) + price * volume;
        decimal nextVolume = (day == _day ? _volume : 0m) + volume;
        decimal next = nextVolume == 0m ? price : nextNotional / nextVolume;

        _day = day;
        _priceVolume = nextNotional;
        _volume = nextVolume;
        Value = next;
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
/// Triple exponential moving average (TEMA): 3*EMA1 - 3*EMA2 + EMA3, where each EMA uses
/// the same period and is fed the output of the previous one. Reduces the lag of a single
/// EMA without the extra phase shift of a simple double smoothing.
/// </summary>
public sealed class TripleExponentialMovingAverage : MovingAverage
{
    private readonly ExponentialMovingAverage _first;
    private readonly ExponentialMovingAverage _second;
    private readonly ExponentialMovingAverage _third;

    public TripleExponentialMovingAverage(int period = MovingAverage.DefaultPeriod, PriceType priceType = PriceType.Last)
        : base("TEMA", period, priceType)
    {
        _first = new ExponentialMovingAverage(period, priceType);
        _second = new ExponentialMovingAverage(period, priceType);
        _third = new ExponentialMovingAverage(period, priceType);
    }

    /// <summary>The first-stage EMA value.</summary>
    public decimal First => _first.Value;

    /// <summary>The second-stage EMA value.</summary>
    public decimal Second => _second.Value;

    /// <summary>The third-stage EMA value.</summary>
    public decimal Third => _third.Value;

    public override void UpdateRaw(decimal value)
    {
        decimal first = _first.Preview(value);
        decimal second = _second.Preview(first);
        decimal third = _third.Preview(second);
        _first.Commit(first);
        _second.Commit(second);
        _third.Commit(third);
        Value = 3m * first - 3m * second + third;
        HasInputs = true;
        Count++;
        // All three stages must have received Period inputs before the textbook TEMA is defined.
        IsInitialized = _third.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _first.Reset();
        _second.Reset();
        _third.Reset();
    }
}
