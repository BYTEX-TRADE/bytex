using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Kaufman's adaptive moving average (KAMA): an exponential average whose smoothing constant
/// adapts to how efficiently price is moving. The efficiency ratio is the absolute net change
/// over the lookback divided by the sum of the absolute one-step changes over the same span, so
/// a straight-line move reads 1 and a round trip back to the start reads 0. The smoothing
/// constant interpolates between the slow and fast EMA constants by that ratio and is then
/// squared, which is what makes KAMA nearly stop in noise and follow closely in a trend.
/// </summary>
/// <remarks>
/// The average is seeded with the mean of the first <c>period</c> inputs; the first adaptive
/// step is taken on the next input, and <see cref="Indicator.IsInitialized"/> is set from that
/// input on. Before the seed is complete <see cref="Value"/> is the running mean of the inputs
/// seen so far. A zero-length price path over the lookback (every input in the window equal)
/// has an efficiency ratio of 0 rather than dividing by zero.
/// </remarks>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    /// <summary>The lookback this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    /// <summary>The fast EMA period Kaufman pairs with the default lookback.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The slow EMA period Kaufman pairs with the default lookback.</summary>
    public const int DefaultSlowPeriod = 30;

    private readonly RollingWindow _window;
    private decimal _seedSum;
    private bool _seeded;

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

        // The efficiency ratio spans `period` one-step changes, which needs period + 1 prices.
        _window = new RollingWindow(period + 1);
    }

    /// <summary>The efficiency-ratio lookback, in inputs.</summary>
    public int Period { get; }

    /// <summary>The EMA period whose constant applies at an efficiency ratio of 1.</summary>
    public int FastPeriod { get; }

    /// <summary>The EMA period whose constant applies at an efficiency ratio of 0.</summary>
    public int SlowPeriod { get; }

    /// <summary>How many inputs have been seen since construction or the last reset.</summary>
    public int Count { get; private set; }

    /// <summary>The adaptive average. The running seed mean until the first adaptive step.</summary>
    public decimal Value { get; private set; }

    /// <summary>
    /// The efficiency ratio of the most recent adaptive step, in the range 0-1.
    /// Zero before the first adaptive step and on a zero-length price path.
    /// </summary>
    public decimal EfficiencyRatio { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        HasInputs = true;
        Count++;
        _window.Add(value);

        if (!_seeded)
        {
            _seedSum += value;
            Value = _seedSum / Count;
            _seeded = Count == Period;
            return;
        }

        decimal path = 0m;
        for (int i = 1; i < _window.Count; i++)
        {
            path += Math.Abs(_window[i] - _window[i - 1]);
        }

        EfficiencyRatio = path == 0m ? 0m : Math.Abs(value - _window[0]) / path;

        decimal fast = 2m / (FastPeriod + 1);
        decimal slow = 2m / (SlowPeriod + 1);
        decimal interpolated = EfficiencyRatio * (fast - slow) + slow;
        decimal smoothing = interpolated * interpolated;

        Value += smoothing * (value - Value);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        _seedSum = 0m;
        _seeded = false;
        Count = 0;
        Value = 0m;
        EfficiencyRatio = 0m;
    }
}
