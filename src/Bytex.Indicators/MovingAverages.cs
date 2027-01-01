using System.Globalization;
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
/// Kaufman's adaptive moving average (KAMA). The efficiency ratio interpolates
/// between the slow and fast EMA weights before the result is squared.
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    /// <summary>The lookback period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    /// <summary>The fast EMA period this indicator is conventionally used with.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The slow EMA period this indicator is conventionally used with.</summary>
    public const int DefaultSlowPeriod = 30;

    private readonly Queue<decimal> _prices;
    private readonly decimal _fastSc;
    private readonly decimal _slowSc;
    private WindowTotal _seed;
    private WindowTotal _path;
    private decimal _previous;
    private decimal _kama;

    public KaufmanAdaptiveMovingAverage(
        int period = DefaultPeriod,
        int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod,
        PriceType priceType = PriceType.Last)
        : base(string.Create(CultureInfo.InvariantCulture, $"KAMA({period},{fastPeriod},{slowPeriod})"), priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);

        Period = period;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _prices = new Queue<decimal>();
        _fastSc = 2m / (fastPeriod + 1m);
        _slowSc = 2m / (slowPeriod + 1m);
    }

    public int Period { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    public decimal Value { get; private set; }

    /// <summary>Efficiency ratio in the range 0 to 1 for the latest lookback window.</summary>
    public decimal EfficiencyRatio { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        if (HasInputs)
        {
            _path = AddDistance(_path, _previous, value);
        }

        _previous = value;
        HasInputs = true;
        if (_prices.Count < Period)
        {
            _prices.Enqueue(value);
            _seed = _seed.Replace(default, value);
            if (_prices.Count == Period)
            {
                _kama = _seed.Divide(Period);
                _seed = default;
            }

            return;
        }

        // The incoming price completes N changes. Measure the whole path before
        // removing the first edge, even for N = 1 where it is the only edge.
        decimal oldest = _prices.Dequeue();
        _prices.Enqueue(value);
        EfficiencyRatio = AddDistance(default, oldest, value).FractionOf(_path);
        decimal next = _prices.Peek();
        _path = _path.Replace(new WindowTotal(Math.Max(oldest, next)), Math.Min(oldest, next));

        decimal smooth = _slowSc + EfficiencyRatio * (_fastSc - _slowSc);
        decimal weight = smooth * smooth;
        if (weight == 1m)
        {
            _kama = value;
        }
        else if (Math.Sign(value) == Math.Sign(_kama))
        {
            _kama += weight * (value - _kama);
        }
        else
        {
            // Opposite signs can overflow the difference even though the blend fits.
            _kama = weight * value + (1m - weight) * _kama;
        }

        Value = _kama;
        IsInitialized = true;
    }

    private static WindowTotal AddDistance(WindowTotal path, decimal a, decimal b) =>
        path.Replace(new WindowTotal(Math.Min(a, b)), Math.Max(a, b));

    public override void Reset()
    {
        base.Reset();
        _prices.Clear();
        _seed = default;
        _path = default;
        _previous = 0m;
        _kama = 0m;
        Value = 0m;
        EfficiencyRatio = 0m;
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
