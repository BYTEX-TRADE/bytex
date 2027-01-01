using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Kaufman's Adaptive Moving Average (KAMA).
/// <para>
/// The efficiency ratio is the absolute net change over the last <c>period</c> steps divided by the sum of the
/// absolute step-by-step changes over the same steps. The smoothing constant interpolates between the fast and slow
/// EMA constants, <c>2 / (fast + 1)</c> and <c>2 / (slow + 1)</c>, and is squared before it is applied:
/// <c>sc = (er * (fastSc - slowSc) + slowSc)^2</c>, then <c>kama = kama + sc * (price - kama)</c>.
/// </para>
/// <para>
/// The first KAMA value is the mean of the first <c>period</c> inputs (the seed). It is published on input
/// number <c>period</c>, and the adaptive recursion starts with input number <c>period</c> + 1, which is
/// also when <see cref="Indicator.IsInitialized"/> becomes true. Before the seed, <see cref="MovingAverage.Value"/> is the mean of
/// the inputs seen so far. A window whose price path has zero length has efficiency 0.
/// </para>
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : MovingAverage
{
    public const int DefaultLookback = 10;
    public const int DefaultFastPeriod = 2;
    public const int DefaultSlowPeriod = 30;

    private readonly decimal[] _prices;
    private readonly decimal _fastSc;
    private readonly decimal _slowSc;
    private int _seen;
    private decimal _seedSum;

    public KaufmanAdaptiveMovingAverage(int period = DefaultLookback, int fastPeriod = DefaultFastPeriod, int slowPeriod = DefaultSlowPeriod, PriceType priceType = PriceType.Last)
        : base("KAMA", period, priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1, nameof(fastPeriod));
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1, nameof(slowPeriod));
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _fastSc = 2m / (fastPeriod + 1m);
        _slowSc = 2m / (slowPeriod + 1m);
        _prices = new decimal[period + 1];
    }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    /// <summary>The efficiency ratio of the latest window, between 0 and 1. Zero until the indicator is initialized.</summary>
    public decimal EfficiencyRatio { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        HasInputs = true;
        Count++;

        // Keep the latest Period + 1 prices in a ring so the window ending at the current input is available.
        _prices[_seen % _prices.Length] = value;
        _seen++;

        if (Count <= Period)
        {
            _seedSum += value;
            Value = _seedSum / Count;
            return;
        }

        decimal change = Math.Abs(value - PriceAgo(Period));
        decimal path = 0m;
        for (int back = 0; back < Period; back++)
        {
            path += Math.Abs(PriceAgo(back) - PriceAgo(back + 1));
        }

        EfficiencyRatio = path == 0m ? 0m : change / path;
        decimal sc = EfficiencyRatio * (_fastSc - _slowSc) + _slowSc;
        sc *= sc;
        Value += sc * (value - Value);
        IsInitialized = true;
    }

    private decimal PriceAgo(int back) => _prices[((_seen - 1 - back) % _prices.Length + _prices.Length) % _prices.Length];

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_prices);
        _seen = 0;
        _seedSum = 0m;
        EfficiencyRatio = 0m;
    }
}
