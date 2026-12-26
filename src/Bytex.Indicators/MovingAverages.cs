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
/// Kaufman's adaptive moving average: an exponential average whose smoothing constant is earned by the efficiency
/// ratio of the lookback and squared, so that a noisy market decays towards the slow constant and a clean trend
/// accelerates towards the fast one.
///
/// <para>
/// Efficiency is the net move |close[i] - close[i - period]| divided by the distance travelled,
/// the sum of |close[k] - close[k - 1]| over the same <c>period</c> steps. A path of zero length carries no
/// direction, so its efficiency reads as 0 (the TA-Lib convention) and the average holds its value under the squared
/// slow constant. The ratio is capped at 1, its bound by the triangle inequality, so decimal rounding can never lift
/// the constant past the fast one.
/// </para>
///
/// <para>
/// The first <c>period</c> prices seed the average with their mean; <see cref="Indicator.IsInitialized"/> turns on with the
/// next price, the first one that has a full lookback of moves behind it. <see cref="FastSc"/> and
/// <see cref="SlowSc"/> are the fast and slow EMA constants 2 / (period + 1) before the interpolation.
/// </para>
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    /// <summary>The lookback this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    /// <summary>The fast EMA period this indicator is conventionally used with.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The slow EMA period this indicator is conventionally used with.</summary>
    public const int DefaultSlowPeriod = 30;

    private readonly RollingWindow _prices;
    private readonly RollingWindow _path;
    private decimal _previous;

    public KaufmanAdaptiveMovingAverage(
        int period = DefaultPeriod,
        int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod,
        PriceType priceType = PriceType.Last)
        : base($"KAMA({period},{fastPeriod},{slowPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        Period = period;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        FastSc = 2m / (fastPeriod + 1m);
        SlowSc = 2m / (slowPeriod + 1m);
        _prices = new RollingWindow(period);
        _path = new RollingWindow(period);
    }

    public int Period { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    /// <summary>The fast EMA constant, 2 / (fastPeriod + 1), before the efficiency interpolation.</summary>
    public decimal FastSc { get; }

    /// <summary>The slow EMA constant, 2 / (slowPeriod + 1), before the efficiency interpolation.</summary>
    public decimal SlowSc { get; }

    /// <summary>The adaptive moving average; zero until the seed window has been seen.</summary>
    public decimal Value { get; private set; }

    /// <summary>Prices received so far.</summary>
    public int Count { get; private set; }

    /// <summary>The efficiency ratio behind the latest value, from 0 (no net movement) to 1 (a straight line). Zero until <see cref="Indicator.IsInitialized"/>.</summary>
    public decimal EfficiencyRatio { get; private set; }

    /// <summary>The squared adaptive constant the latest value was moved by. Zero until <see cref="Indicator.IsInitialized"/>.</summary>
    public decimal SmoothingConstant { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        if (!HasInputs)
        {
            _previous = value;
            _prices.Add(value);
            HasInputs = true;
            Count = 1;
            if (Count == Period)
            {
                Value = _prices.Average;
            }

            return;
        }

        _path.Add(Math.Abs(value - _previous));
        _previous = value;

        if (Count < Period)
        {
            _prices.Add(value);
            Count++;
            if (Count == Period)
            {
                // Seed with the mean of the first window: the level the smoothing starts from before a full lookback of moves exists.
                Value = _prices.Average;
            }

            return;
        }

        decimal change = value - _prices.Oldest;
        decimal volatility = _path.Sum;
        decimal efficiency = volatility == 0m ? 0m : Math.Abs(change) / volatility;
        if (efficiency > 1m)
        {
            efficiency = 1m;
        }

        decimal constant = efficiency * (FastSc - SlowSc) + SlowSc;
        constant *= constant;
        EfficiencyRatio = efficiency;
        SmoothingConstant = constant;
        if (value != Value)
        {
            Value += constant * (value - Value);
        }

        _prices.Add(value);
        Count++;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _prices.Clear();
        _path.Clear();
        _previous = 0m;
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
