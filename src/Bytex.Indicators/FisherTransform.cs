using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Fisher Transform (Ehlers): the median price is normalized to its position
/// in the period range, smoothed recursively, and passed through the inverse
/// hyperbolic tangent so turning points stand out as sharp peaks.
///
///   value  = 0.66 * ((price - min) / (max - min) - 0.5) + 0.67 * previous value,
///            clamped to +/-0.999
///   fisher = 0.5 * ln((1 + value) / (1 - value)) + 0.5 * previous fisher
///   trigger = previous fisher
///
/// Seeding: the recursion starts on the first full window (bar
/// <see cref="Period"/>) with previous value and previous fisher both 0, so
/// <see cref="Trigger"/> is 0 on that bar; before it both outputs stay 0 and
/// <see cref="Indicator.IsInitialized"/> is false. A flat window (max == min)
/// has no position to measure, so the normalized term is its midpoint 0.5 and
/// the smoothed value simply decays toward 0.
/// </summary>
public sealed class FisherTransform : Indicator
{
    public const int DefaultPeriod = 10;

    private readonly RollingWindow _medians;
    private decimal _value;

    public FisherTransform(int period = DefaultPeriod)
        : base($"FISHER({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _medians = new RollingWindow(period);
    }

    public int Period => _medians.Capacity;

    /// <summary>The Fisher line.</summary>
    public decimal Value { get; private set; }

    /// <summary>The previous bar's Fisher line, the signal it is crossed against.</summary>
    public decimal Trigger { get; private set; }

    public override void Update(Bar bar) => Add((bar.High.Value + bar.Low.Value) / 2m);

    /// <summary>
    /// Feeds a single value as the median price, for a caller with no bars: a
    /// quote or a trade has no range, so its price IS its median price.
    /// </summary>
    public override void UpdateRaw(decimal value) => Add(value);

    public override void Reset()
    {
        base.Reset();
        _medians.Clear();
        _value = 0m;
        Value = 0m;
        Trigger = 0m;
    }

    private void Add(decimal medianPrice)
    {
        _medians.Add(medianPrice);
        HasInputs = true;
        if (!_medians.IsFull)
        {
            return;
        }

        decimal highest = _medians.Max();
        decimal lowest = _medians.Min();
        decimal range = highest - lowest;
        decimal position = range == 0m ? 0.5m : (medianPrice - lowest) / range;
        _value = 0.66m * (position - 0.5m) + 0.67m * _value;
        _value = Math.Clamp(_value, -0.999m, 0.999m);
        Trigger = Value;
        // 0.5 * ln((1 + v) / (1 - v)) is atanh(v); computing it as a decimal
        // series keeps the indicator in decimal like the rest of the library
        // instead of dropping to double for Math.Log.
        Value = Atanh(_value) + 0.5m * Trigger;
        IsInitialized = true;
    }

    // atanh(v) = 0.5 * ln((1 + v) / (1 - v)). The direct series converges too
    // slowly near the +/-0.999 clamp, so reduce by powers of two first:
    // ln(x) = k * ln(2) + ln(m) with m in [1, 2), where the series argument
    // (m - 1) / (m + 1) is at most 1/3 and each term shrinks by 1/9.
    private static decimal Atanh(decimal value)
    {
        if (value == 0m)
        {
            return 0m;
        }

        decimal x = (1m + value) / (1m - value);
        int k = 0;
        while (x >= 2m)
        {
            x /= 2m;
            k++;
        }

        while (x < 1m)
        {
            x *= 2m;
            k--;
        }

        decimal t = (x - 1m) / (x + 1m);
        decimal tSquared = t * t;
        decimal term = t;
        decimal sum = 0m;
        for (int n = 1; term != 0m; n += 2)
        {
            decimal next = sum + term / n;
            if (next == sum)
            {
                break;
            }

            sum = next;
            term *= tSquared;
        }

        const decimal Ln2 = 0.69314718055994530941723212146m;
        return (k * Ln2) / 2m + sum;
    }
}
