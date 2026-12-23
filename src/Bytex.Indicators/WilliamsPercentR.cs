using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R momentum oscillator, measuring the close relative to the highest high and lowest low over the period.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    private readonly int _period;
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;

    /// <summary>%R when the window is flat: the close is neither at a high nor at a low, so it reads as the midpoint.</summary>
    private const decimal NeutralValue = -50m;

    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    public WilliamsPercentR(int period = DefaultPeriod)
        : base($"WILLR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period => _period;

    /// <summary>Value in the range −100 to 0.</summary>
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
