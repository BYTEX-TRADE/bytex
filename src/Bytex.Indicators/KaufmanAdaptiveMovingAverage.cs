using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Kaufman's adaptive moving average (KAMA). The smoothing constant follows the
/// efficiency ratio: near 1 in a clean trend (fast), near 0 in noise (slow).
/// ER = |price - price[period]| / sum of |price[i] - price[i-1]| over the period.
/// SC = (ER * (fast - slow) + slow)^2, fast = 2/(fastPeriod+1), slow = 2/(slowPeriod+1).
/// Seeded with the simple average of the first <c>period</c> values; that seed is
/// the first initialized value. Decimal arithmetic only.
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : MovingAverage
{
    public const int DefaultFastPeriod = 2;
    public const int DefaultSlowPeriod = 30;

    private readonly RollingWindow _window;
    private readonly decimal _fast;
    private readonly decimal _slow;

    public KaufmanAdaptiveMovingAverage(int period = 10, int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod, PriceType priceType = PriceType.Last)
        : base("KAMA", period, priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _fast = 2m / (fastPeriod + 1m);
        _slow = 2m / (slowPeriod + 1m);
        _window = new RollingWindow(period + 1);
    }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    /// <summary>Efficiency ratio of the latest update, 0-1; 0 before initialization.</summary>
    public decimal EfficiencyRatio { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _window.Add(value);
        HasInputs = true;
        Count++;

        if (Count < Period)
        {
            return;
        }

        if (!IsInitialized)
        {
            // Seed: simple average of the first Period values (window holds Period+1
            // slots; before it fills, every value seen so far is in it).
            Value = _window.Sum / Count;
            IsInitialized = true;
            return;
        }

        decimal change = Math.Abs(value - _window.Oldest);
        decimal volatility = 0m;
        for (int i = 1; i < _window.Count; i++)
        {
            volatility += Math.Abs(_window[i] - _window[i - 1]);
        }

        EfficiencyRatio = volatility == 0m ? 0m : change / volatility;
        decimal sc = EfficiencyRatio * (_fast - _slow) + _slow;
        sc *= sc;
        Value += sc * (value - Value);
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        EfficiencyRatio = 0m;
    }
}
