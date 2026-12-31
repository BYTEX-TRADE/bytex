using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R: -(highest high - close) / (highest high - lowest low) * 100
/// over the period. Range -100 (close on the low) to 0 (close on the high).
/// A flat window has no range to measure; it reads as the -50 midpoint,
/// matching how Stochastics reports a zero range.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;

    public WilliamsPercentR(int period = DefaultPeriod)
        : base($"WILLR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        _highs.Add(high);
        _lows.Add(low);
        HasInputs = true;
        decimal highest = _highs.Max();
        decimal range = highest - _lows.Min();
        Value = range == 0m ? -50m : -(highest - close) / range * 100m;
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
