// Intended location: src/Bytex.Indicators/WilliamsPercentR.cs
// (new file; also add the factory line and docs row in APPLY.md)
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R: where the close sits inside the period's high-low range,
/// 0 at the highest high and -100 at the lowest low.
/// %R = (HH - close) / (HH - LL) * -100 over the last <c>period</c> bars.
/// A flat window (HH == LL) reads as the -50 midpoint, the same convention
/// <see cref="Stochastics"/> uses for a zero range, rather than dividing by zero.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>%R when the window is flat: the close is neither at a high nor at a low.</summary>
    private const decimal NeutralValue = -50m;

    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;

    public WilliamsPercentR(int period = DefaultPeriod)
        : base($"WILLR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period { get; }

    /// <summary>Value in the range -100 to 0.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        _highs.Add(high);
        _lows.Add(low);
        HasInputs = true;
        decimal highest = _highs.Max();
        decimal lowest = _lows.Min();
        decimal range = highest - lowest;
        Value = range == 0m ? NeutralValue : (highest - close) / range * -Scales.Percent;
        // The textbook value needs the full window; before that the range is
        // still filling and Value is not the defined %R.
        IsInitialized = _highs.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        Value = 0m;
    }
}
