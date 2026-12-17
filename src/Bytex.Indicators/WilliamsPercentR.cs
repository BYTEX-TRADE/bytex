using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R measures the latest close's position in the rolling high-low range.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    /// <summary>The period conventionally used for Williams %R.</summary>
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

    /// <summary>The latest Williams %R value, in the range −100 to 0.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    /// <summary>Treats a raw value as a zero-range bar at that price.</summary>
    public override void UpdateRaw(decimal value) => Update(value, value, value);

    /// <summary>Updates the indicator with one bar's high, low, and close.</summary>
    public void Update(decimal high, decimal low, decimal close)
    {
        _highs.Add(high);
        _lows.Add(low);
        HasInputs = true;

        if (!_highs.IsFull)
        {
            return;
        }

        decimal highestHigh = _highs.Max();
        decimal lowestLow = _lows.Min();
        decimal range = highestHigh - lowestLow;
        Value = range == 0m ? -50m : -100m * (highestHigh - close) / range;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        Value = 0m;
    }
}
