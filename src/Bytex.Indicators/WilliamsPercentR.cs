using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R: %R = (HH - close) / (HH - LL) * -100 over the period.
/// Range -100..0; -100 = close on the low, 0 = close on the high.
/// Flat window (HH == LL) reads -50, the midpoint, mirroring Stochastics.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    public const int DefaultPeriod = 14;
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private const decimal NeutralValue = -50m;

    public WilliamsPercentR(int period = DefaultPeriod)
        : base($"WILLR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period { get; }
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
        Value = range == 0m ? NeutralValue : (highest - close) / range * -100m;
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
