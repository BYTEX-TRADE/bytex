using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex Indicator (Botes and Siepman, 2010): two lines that compare directional
/// movement with true range over the same window. For each bar after the first,
/// positive movement is |high - previous low|, negative movement is
/// |low - previous high|, and true range also takes the previous close into
/// account. <see cref="Plus"/> and <see cref="Minus"/> are the sums of the two
/// movements over the last <see cref="Period"/> bar-to-bar transitions, each
/// divided by the summed true range over those transitions.
/// </summary>
/// <remarks>
/// The period counts transitions, not bars, so the first value needs
/// <c>Period + 1</c> bars and <see cref="Indicator.IsInitialized"/> only turns
/// true then; both lines read zero before that. A window whose true ranges sum
/// to zero (every bar flat at the same price) reads zero on both lines instead
/// of dividing by zero.
/// </remarks>
public sealed class VortexIndicator : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private readonly RollingWindow _plusMovement;
    private readonly RollingWindow _minusMovement;
    private readonly RollingWindow _trueRange;
    private decimal _previousHigh;
    private decimal _previousLow;
    private decimal _previousClose;

    public VortexIndicator(int period = DefaultPeriod)
        : base($"VORTEX({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
        _plusMovement = new RollingWindow(period);
        _minusMovement = new RollingWindow(period);
        _trueRange = new RollingWindow(period);
    }

    public int Period => _period;

    /// <summary>Positive Vortex line: summed |high - previous low| over summed true range.</summary>
    public decimal Plus { get; private set; }

    /// <summary>Negative Vortex line: summed |low - previous high| over summed true range.</summary>
    public decimal Minus { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        if (HasInputs)
        {
            _plusMovement.Add(Math.Abs(high - _previousLow));
            _minusMovement.Add(Math.Abs(low - _previousHigh));
            _trueRange.Add(Math.Max(
                high - low,
                Math.Max(Math.Abs(high - _previousClose), Math.Abs(low - _previousClose))));

            if (_trueRange.IsFull)
            {
                decimal range = _trueRange.Sum;
                Plus = range == 0m ? 0m : _plusMovement.Sum / range;
                Minus = range == 0m ? 0m : _minusMovement.Sum / range;
                IsInitialized = true;
            }
        }

        _previousHigh = high;
        _previousLow = low;
        _previousClose = close;
        HasInputs = true;
    }

    public override void Reset()
    {
        base.Reset();
        _plusMovement.Clear();
        _minusMovement.Clear();
        _trueRange.Clear();
        _previousHigh = 0m;
        _previousLow = 0m;
        _previousClose = 0m;
        Plus = 0m;
        Minus = 0m;
    }
}
