using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R momentum oscillator: where the close sits inside the highest-high to lowest-low
/// range of the last <see cref="Period"/> bars, scaled to −100 (close at the low) to 0 (close at the high).
/// It is the stochastic %K of the same window, shifted by −100: %R = %K − 100.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>%R when the window is flat: the close is neither at a high nor at a low, so it reads as the midpoint.</summary>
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

    /// <summary>Value in the range −100 to 0 for bar input (close inside the window's high–low range).</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        // Prepare both windows before publishing either, so the value is read from the window
        // that includes this bar on both sides or from neither (the Stochastics pattern).
        var highs = _highs.Prepare(high);
        var lows = _lows.Prepare(low);
        decimal highest = highs.Max();
        decimal lowest = lows.Min();
        decimal range = highest - lowest;
        Value = range == 0m ? NeutralValue : (highest - close) / range * -Scales.Percent;
        highs.Commit();
        lows.Commit();
        HasInputs = true;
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
