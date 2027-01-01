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
/// Kaufman's adaptive moving average. The smoothing constant follows the efficiency ratio of the
/// last <see cref="LookbackPeriod"/> price changes - net change over total path length - interpolated
/// between the slow and fast EMA constants and squared, so a clean trend is tracked closely and
/// directionless noise is smoothed hard. Seeded with the mean of the first
/// <see cref="LookbackPeriod"/> prices; the first adaptive value is the next input after that.
/// A flat price path has efficiency 0 rather than dividing by zero.
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    /// <summary>The lookback this indicator is conventionally used with.</summary>
    public const int DefaultLookbackPeriod = 10;

    /// <summary>The fast EMA period this indicator is conventionally used with.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The slow EMA period this indicator is conventionally used with.</summary>
    public const int DefaultSlowPeriod = 30;

    // 窗口要装 lookback+1 个价格：效率比需要 lookback 段涨跌，即 lookback+1 个点。
    private readonly RollingWindow _window;
    private readonly decimal _fastConstant;
    private readonly decimal _slowConstant;

    public KaufmanAdaptiveMovingAverage(
        int lookbackPeriod = DefaultLookbackPeriod,
        int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod,
        PriceType priceType = PriceType.Last)
        : base($"KAMA({lookbackPeriod},{fastPeriod},{slowPeriod})", priceType)
    {
        // 三个周期各自校验并报自己的参数名，照 Stochastics 的先例，方便调用方定位写错的那个。
        ArgumentOutOfRangeException.ThrowIfLessThan(lookbackPeriod, 1);
        // 窗口容量是 lookback+1，int.MaxValue 会溢出成负数，显式拒绝。
        ArgumentOutOfRangeException.ThrowIfEqual(lookbackPeriod, int.MaxValue);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        LookbackPeriod = lookbackPeriod;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _window = new RollingWindow(lookbackPeriod + 1);
        // 快慢平滑常数就是对应周期的 EMA alpha = 2 / (N + 1)，与 ExponentialMovingAverage 一致。
        _fastConstant = 2m / ((decimal)fastPeriod + 1m);
        _slowConstant = 2m / ((decimal)slowPeriod + 1m);
    }

    public int LookbackPeriod { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    public decimal Value { get; private set; }

    /// <summary>The efficiency ratio of the most recent adaptive update, 0 until the first one.</summary>
    public decimal EfficiencyRatio { get; private set; }

    public int Count { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _window.Add(value);
        HasInputs = true;
        Count++;

        if (Count <= LookbackPeriod)
        {
            // 预热期：Value 先报已见价格的均值（照 SMA 的部分窗口约定），
            // 第 LookbackPeriod 个价格进来时这个均值就是种子，但还不是自适应值，不算初始化。
            Value = _window.Average;
            return;
        }

        // 效率比 = |净变化| / 路径总长；全平路径总长为 0，按规格约定效率为 0，不除零。
        decimal pathLength = 0m;
        for (int i = 1; i < _window.Count; i++)
        {
            pathLength += Math.Abs(_window[i] - _window[i - 1]);
        }

        EfficiencyRatio = pathLength == 0m
            ? 0m
            : Math.Abs(value - _window.Oldest) / pathLength;

        // 平滑常数在慢、快常数之间按效率比插值后平方，这是 KAMA 区别于普通自适应 EMA 的关键一步。
        decimal interpolated = EfficiencyRatio * (_fastConstant - _slowConstant) + _slowConstant;
        decimal smoothing = interpolated * interpolated;
        Value += smoothing * (value - Value);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        Value = 0m;
        EfficiencyRatio = 0m;
        Count = 0;
    }
}
