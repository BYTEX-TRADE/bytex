using System.Globalization;
using System.Numerics;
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
/// Kaufman's Adaptive Moving Average (KAMA).
///
/// <para>
/// Scales its smoothing constant between the slow and fast EMA constants by the squared efficiency ratio over
/// <see cref="Period"/> steps, where efficiency is the absolute net price change divided by the sum of absolute
/// bar-to-bar changes (and zero on a zero-length path). Seeded with the arithmetic mean of the first
/// <see cref="Period"/> inputs; <see cref="Indicator.IsInitialized"/> becomes <see langword="true"/> on input
/// <c>Period + 1</c>, when the first full-lookback efficiency ratio and adaptive update are produced.
/// </para>
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    private static readonly BigInteger _scale28 = BigInteger.Pow(10, 28);

    /// <summary>The efficiency-ratio lookback period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    /// <summary>The fast EMA constant period this indicator is conventionally used with.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The slow EMA constant period this indicator is conventionally used with.</summary>
    public const int DefaultSlowPeriod = 30;

    private readonly decimal _fastAlpha;
    private readonly decimal _slowAlpha;
    private readonly decimal[] _prices;
    private readonly decimal[] _absChanges;
    private WindowTotal _seedTotal;
    private WindowTotal _volatility;
    private int _priceHead;
    private int _changeHead;
    private int _changeCount;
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
        _fastAlpha = 2m / (fastPeriod + 1m);
        _slowAlpha = 2m / (slowPeriod + 1m);
        _prices = new decimal[period];
        _absChanges = new decimal[period];
    }

    public int Period { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    public decimal Value { get; private set; }

    /// <summary>Latest efficiency ratio in [0, 1]; zero when the price path over <see cref="Period"/> steps has zero length.</summary>
    public decimal EfficiencyRatio { get; private set; }

    public int Count { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        if (Count < Period)
        {
            WindowTotal nextSeed = _seedTotal.Replace(default, value);
            WindowTotal nextVolatility = _volatility;
            decimal step = 0m;
            bool hasStep = Count > 0;
            if (hasStep)
            {
                step = Math.Abs(value - _previous);
                nextVolatility = _volatility.Replace(default, step).TryCompact();
            }

            decimal seed = Count + 1 == Period ? nextSeed.Divide(Period) : 0m;

            _seedTotal = nextSeed;
            if (hasStep)
            {
                _absChanges[_changeHead] = step;
                _changeHead = (_changeHead + 1) % Period;
                _changeCount++;
                _volatility = nextVolatility;
            }

            _prices[_priceHead] = value;
            _priceHead = (_priceHead + 1) % Period;
            _previous = value;
            Count++;
            HasInputs = true;

            if (Count == Period)
            {
                _kama = seed;
                Value = seed;
            }

            return;
        }

        decimal oldest = _prices[_priceHead];
        decimal currentStep = Math.Abs(value - _previous);
        decimal evictedStep = _changeCount == Period ? _absChanges[_changeHead] : 0m;
        WindowTotal updatedVolatility = _volatility.Replace(new WindowTotal(evictedStep), currentStep).TryCompact();
        decimal efficiency = ComputeEfficiency(value, oldest, updatedVolatility);
        decimal interpolated = efficiency * (_fastAlpha - _slowAlpha) + _slowAlpha;
        decimal smoothing = interpolated * interpolated;
        decimal nextKama = StepKama(_kama, value, smoothing);

        _absChanges[_changeHead] = currentStep;
        _changeHead = (_changeHead + 1) % Period;
        if (_changeCount < Period)
        {
            _changeCount++;
        }

        _volatility = updatedVolatility;
        _prices[_priceHead] = value;
        _priceHead = (_priceHead + 1) % Period;
        _previous = value;
        _kama = nextKama;
        Value = nextKama;
        EfficiencyRatio = efficiency;
        Count++;
        HasInputs = true;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_prices);
        Array.Clear(_absChanges);
        _seedTotal = default;
        _volatility = default;
        _priceHead = 0;
        _changeHead = 0;
        _changeCount = 0;
        _previous = 0m;
        _kama = 0m;
        Value = 0m;
        EfficiencyRatio = 0m;
        Count = 0;
    }

    private static decimal ComputeEfficiency(decimal current, decimal oldest, WindowTotal volatility)
    {
        if (!volatility.IsExact)
        {
            decimal totalPath = volatility.RawValue;
            if (totalPath == 0m)
            {
                return 0m;
            }

            try
            {
                decimal net = Math.Abs(current - oldest);
                return net >= totalPath ? 1m : net / totalPath;
            }
            catch (OverflowException)
            {
                // Fall through to exact BigInteger arithmetic when current - oldest exceeds decimal range.
            }
        }

        BigInteger denominator = volatility.ExactUnits;
        if (denominator.IsZero)
        {
            return 0m;
        }

        BigInteger numerator = BigInteger.Abs(WindowTotal.ToUnits(current) - WindowTotal.ToUnits(oldest));
        if (numerator >= denominator)
        {
            return 1m;
        }

        BigInteger scaled = numerator * _scale28;
        BigInteger quotient = BigInteger.DivRem(scaled, denominator, out BigInteger remainder);
        int half = (2 * remainder).CompareTo(denominator);
        if (half > 0 || (half == 0 && !quotient.IsEven))
        {
            quotient++;
        }

        if (quotient >= _scale28)
        {
            return 1m;
        }

        return new decimal(
            unchecked((int)(uint)(quotient & uint.MaxValue)),
            unchecked((int)(uint)((quotient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)(quotient >> 64)),
            false,
            28);
    }

    private static decimal StepKama(decimal previous, decimal price, decimal smoothing)
    {
        if (price == previous)
        {
            return previous;
        }

        try
        {
            return previous + smoothing * (price - previous);
        }
        catch (OverflowException)
        {
            return smoothing * price + (1m - smoothing) * previous;
        }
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
