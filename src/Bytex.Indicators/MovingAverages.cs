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
/// Kaufman's adaptive moving average (KAMA), which scales its exponential smoothing factor between
/// <c>fastPeriod</c> and <c>slowPeriod</c> according to the price efficiency ratio
/// over <c>period</c> price changes.
/// <para>
/// Follows Kaufman's original seeding convention: the <c>period</c>-th observation seeds the recursive average,
/// and the first adaptive output (and <see cref="Indicator.IsInitialized"/>) is produced on observation
/// <c>period + 1</c>, once a full window of <c>period</c> price changes exists. When volatility over the window
/// is zero, <see cref="EfficiencyRatio"/> is zero and the average holds the flat price without drift.
/// </para>
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    /// <summary>The conventional efficiency-ratio lookback period.</summary>
    public const int DefaultPeriod = 10;

    /// <summary>The conventional fast EMA period applied at maximum efficiency.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The conventional slow EMA period applied at minimum efficiency.</summary>
    public const int DefaultSlowPeriod = 30;

    private readonly decimal _fastAlpha;
    private readonly decimal _slowAlpha;
    private readonly decimal[] _prices;
    private readonly RollingWindow _volatility;
    private int _head;
    private int _buffered;
    private decimal _previous;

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
        if (fastPeriod >= slowPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(fastPeriod), fastPeriod, "Fast period must be less than slow period.");
        }

        Period = period;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _fastAlpha = 2m / (fastPeriod + 1m);
        _slowAlpha = 2m / (slowPeriod + 1m);
        _prices = new decimal[period + 1];
        _volatility = new RollingWindow(period);
    }

    public int Period { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    public decimal Value { get; private set; }

    /// <summary>Efficiency ratio in [0, 1]: net change divided by the sum of absolute bar-to-bar changes.</summary>
    public decimal EfficiencyRatio { get; private set; }

    /// <summary>Squared adaptive smoothing constant applied to the latest update.</summary>
    public decimal SmoothingConstant { get; private set; }

    public int Count { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        // Commit volatility before mutating the ring buffer so an overflow leaves state unchanged.
        if (_buffered > 0)
        {
            decimal prevPrice = _prices[(_head - 1 + _prices.Length) % _prices.Length];
            decimal step = Math.Abs(value - prevPrice);
            _volatility.Add(step);
        }

        _prices[_head] = value;
        _head = (_head + 1) % _prices.Length;
        if (_buffered < _prices.Length)
        {
            _buffered++;
        }

        HasInputs = true;
        Count++;

        if (_buffered < _prices.Length)
        {
            if (_buffered == Period)
            {
                _previous = value;
            }

            return;
        }

        decimal oldest = _prices[_head];
        decimal change = Math.Abs(value - oldest);
        decimal volatility = _volatility.Sum;
        decimal efficiencyRatio = volatility == 0m
            ? 0m
            : change >= volatility ? 1m : change / volatility;
        decimal scaled = efficiencyRatio * (_fastAlpha - _slowAlpha) + _slowAlpha;
        decimal smoothingConstant = scaled * scaled;
        decimal next = value == _previous
            ? _previous
            : _previous + smoothingConstant * (value - _previous);

        _previous = next;
        Value = next;
        EfficiencyRatio = efficiencyRatio;
        SmoothingConstant = smoothingConstant;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_prices);
        _volatility.Clear();
        _head = 0;
        _buffered = 0;
        _previous = 0m;
        Value = 0m;
        EfficiencyRatio = 0m;
        SmoothingConstant = 0m;
        Count = 0;
    }
}
