using Bytex.Core.Model.Primitives;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R: where the close sits inside the highest-high/lowest-low range of the last N bars,
/// from -100 (close at the low) to 0 (close at the high).
/// </summary>
public sealed class WilliamsR : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>%R when the window is flat: the close is neither at a high nor at a low, so it reads as the middle.</summary>
    private const decimal NeutralValue = -50m;

    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;

    public WilliamsR(int period = DefaultPeriod)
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
        decimal lowest = _lows.Min();
        decimal range = highest - lowest;

        // The mirror image of %K: %K measures the distance up from the low, %R the distance down from the high.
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
