using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Kaufman's Adaptive Moving Average (Kaufman, 1995). The smoothing constant adapts to the
/// efficiency ratio: the absolute net change over the lookback divided by the sum of the absolute
/// bar-to-bar changes over the same lookback. The constant interpolates between the fast and slow
/// EMA constants (2 / (period + 1)) and is squared before it is applied to the gap between the
/// price and the previous value.
/// <para>
/// The first <c>lookback</c> inputs only fill the window. The value is seeded with the mean of
/// those inputs, and the first adapted value is produced on input <c>lookback + 1</c>, which is
/// also when <see cref="Indicator.IsInitialized"/> becomes true. A window whose price path has
/// zero length (every change is zero) has efficiency 0, so the average moves at the slow constant.
/// All arithmetic is <see cref="decimal"/>.
/// </para>
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : MovingAverage
{
    /// <summary>The efficiency-ratio lookback used when a caller names none.</summary>
    public const int DefaultLookback = 10;

    /// <summary>The fast EMA period used when a caller names none.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The slow EMA period used when a caller names none.</summary>
    public const int DefaultSlowPeriod = 30;

    private RollingWindow _prices;

    public KaufmanAdaptiveMovingAverage(
        int lookback = DefaultLookback,
        int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod,
        PriceType priceType = PriceType.Last)
        : base("KAMA", lookback, priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        Lookback = lookback;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        FastConstant = 2m / (fastPeriod + 1);
        SlowConstant = 2m / (slowPeriod + 1);
        _prices = new RollingWindow(lookback + 1);
    }

    /// <summary>The number of bar-to-bar changes in the efficiency-ratio window.</summary>
    public int Lookback { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    /// <summary>2 / (fast period + 1).</summary>
    public decimal FastConstant { get; }

    /// <summary>2 / (slow period + 1).</summary>
    public decimal SlowConstant { get; }

    /// <summary>The efficiency ratio of the latest window, between 0 and 1. Zero until the first adapted value.</summary>
    public decimal EfficiencyRatio { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _prices.Add(value);
        HasInputs = true;
        Count++;

        if (Count < Lookback)
        {
            return;
        }

        if (Count == Lookback)
        {
            // Seed: the mean of the first window.
            decimal sum = 0m;
            for (int i = 0; i < _prices.Count; i++)
            {
                sum += _prices[i];
            }

            Value = sum / Lookback;
            return;
        }

        decimal change = Math.Abs(_prices.Latest - _prices.Oldest);
        decimal path = 0m;
        for (int i = 1; i < _prices.Count; i++)
        {
            path += Math.Abs(_prices[i] - _prices[i - 1]);
        }

        EfficiencyRatio = path == 0m ? 0m : change / path;
        decimal smoothing = EfficiencyRatio * (FastConstant - SlowConstant) + SlowConstant;
        smoothing *= smoothing;
        Value += smoothing * (value - Value);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        EfficiencyRatio = 0m;
        _prices = new RollingWindow(Lookback + 1);
    }
}
