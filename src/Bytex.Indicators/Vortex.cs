using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex indicator (Botes and Siepman): the positive and negative vortex lines, each the sum of directional
/// movement over the period divided by the summed true range over the same period. Positive movement is
/// |high - previous low|, negative movement is |low - previous high|, and true range includes the previous close.
/// </summary>
public sealed class VortexIndicator : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _plusMovement;
    private readonly RollingWindow _minusMovement;
    private readonly RollingWindow _trueRange;
    private decimal _lastHigh;
    private decimal _lastLow;
    private decimal _lastClose;

    public VortexIndicator(int period = DefaultPeriod)
        : base($"VORTEX({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _plusMovement = new RollingWindow(period);
        _minusMovement = new RollingWindow(period);
        _trueRange = new RollingWindow(period);
    }

    public decimal Plus { get; private set; }

    public decimal Minus { get; private set; }

    public decimal Value => Plus - Minus;

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        if (!HasInputs)
        {
            // Directional movement is measured between bars, so the first bar only seeds the previous values.
            _lastHigh = high;
            _lastLow = low;
            _lastClose = close;
            HasInputs = true;
            return;
        }

        _plusMovement.Add(Math.Abs(high - _lastLow));
        _minusMovement.Add(Math.Abs(low - _lastHigh));
        _trueRange.Add(Math.Max(high - low, Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose))));

        _lastHigh = high;
        _lastLow = low;
        _lastClose = close;

        if (_trueRange.Sum == 0m)
        {
            // Bars without any range carry no movement either; report zero rather than divide by zero.
            Plus = 0m;
            Minus = 0m;
        }
        else
        {
            Plus = _plusMovement.Sum / _trueRange.Sum;
            Minus = _minusMovement.Sum / _trueRange.Sum;
        }

        // The lines are reported from the partial sums while the windows fill, as the average true range reports its
        // running mean; IsInitialized marks the first value built from a full period of bar-to-bar moves.
        IsInitialized = _trueRange.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _plusMovement.Clear();
        _minusMovement.Clear();
        _trueRange.Clear();
        _lastHigh = _lastLow = _lastClose = 0m;
        Plus = Minus = 0m;
    }
}
