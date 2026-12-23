using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness index (CHOP): how much of the movement inside the window was given back, on a 0-100 scale.
///
/// <para>
/// CHOP = 100 * log10(sum of the window's true ranges / (highest high - lowest low)) / log10(period).
/// When every bar's true range adds up to the whole range the price ran one way and the index sits at 0; the further
/// the true ranges exceed the net move - the price wandered out and back - the higher it climbs. The usual reading is
/// that values above 61.8 mark a choppy, range-bound market and values below 38.2 a trending one.
/// </para>
///
/// <para>
/// The true range of the first bar is its high-low range: there is no previous close yet. A gap from the bar before
/// the window can put one true range far above the window's own range, and the index is not clipped to 100 when it
/// does: a jump that landed inside the window is movement the window did not give back.
/// </para>
/// </summary>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>The value reported for a window whose highs and lows are all equal: the ratio has no range below it.</summary>
    private const decimal NeutralValue = 50m;

    private const int RootHalvings = 4;
    private const decimal Ln10 = 2.302585092994045684017991455m;

    private readonly int _period;
    private readonly RollingWindow _trueRanges;
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private readonly decimal _log10Period;
    private decimal _lastClose;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base($"CHOP({period})")
    {
        // log10(1) is zero, so a period of one leaves the index nothing to divide by.
        if (period < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(period), period, "The choppiness index needs a period of at least 2.");
        }

        _period = period;
        _trueRanges = new RollingWindow(period);
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
        _log10Period = Log10(period);
    }

    public int Period => _period;

    /// <summary>The choppiness index, 0-100 (above 100 only after a gap from before the window); see the class remarks.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        decimal trueRange = high - low;
        if (HasInputs)
        {
            trueRange = Math.Max(trueRange, Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose)));
        }

        _lastClose = close;
        HasInputs = true;
        _trueRanges.Add(trueRange);
        _highs.Add(high);
        _lows.Add(low);

        if (!_highs.IsFull)
        {
            return;
        }

        decimal range = _highs.Max() - _lows.Min();
        Value = range == 0m
            ? NeutralValue
            : Scales.Percent * Log10(_trueRanges.Sum / range) / _log10Period;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _trueRanges.Clear();
        _highs.Clear();
        _lows.Clear();
        _lastClose = 0m;
        Value = 0m;
    }

    /// <summary>
    /// Base-10 logarithm to decimal precision for a positive value: take the power of ten out, halve the remainder
    /// with four square roots, and sum the atanh series of what is left (the ratio is then below 0.08).
    /// </summary>
    private static decimal Log10(decimal value)
    {
        if (value <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        int exponent = 0;
        while (value >= 10m)
        {
            value /= 10m;
            exponent++;
        }

        while (value < 1m)
        {
            value *= 10m;
            exponent--;
        }

        decimal root = value;
        for (int i = 0; i < RootHalvings; i++)
        {
            root = DecimalMath.Sqrt(root);
        }

        decimal y = (root - 1m) / (root + 1m);
        decimal y2 = y * y;
        decimal term = y;
        decimal sum = y;
        for (int denominator = 3; denominator < 100; denominator += 2)
        {
            term *= y2;
            decimal add = term / denominator;
            if (add == 0m)
            {
                break;
            }

            sum += add;
        }

        decimal lnValue = 2m * sum * (1 << RootHalvings) + exponent * Ln10;
        return lnValue / Ln10;
    }
}
