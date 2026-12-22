using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R: where the close sits inside the last N bars' high-low range, scaled to -100..0.
/// %R = -100 * (highest high - close) / (highest high - lowest low). It is the stochastic %K
/// reflected: %R = %K - 100 on the same window, which the tests pin down.
/// A flat window has no range to sit inside, so the value reads -50 (the middle), matching the
/// neutral reading Stochastics uses for %K.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>%R when the window is flat: the close is neither at a high nor at a low, so it reads as the middle.</summary>
    private const decimal NeutralValue = -Scales.Percent / 2m;

    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;

    public WilliamsPercentR(int period = DefaultPeriod)
        : base($"WILLR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period => _highs.Capacity;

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
        Value = range == 0m ? NeutralValue : -Scales.Percent * (highest - close) / range;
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
