using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex Indicator (Botes and Siepman, 2010). Two lines compare the range a bar travels against the range the
/// previous bar left behind: VI+ sums |high - previous low|, VI- sums |low - previous high|, and both are divided by
/// the same sum of true ranges. A sustained move in one direction lifts that line and leaves the other near zero;
/// the two crossing is the signal the indicator is read for.
/// </summary>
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
    private bool _hasPrevious;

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

    /// <summary>The upward line, VI+.</summary>
    public decimal Plus { get; private set; }

    /// <summary>The downward line, VI-.</summary>
    public decimal Minus { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    // A single price carries no high, low or close of its own, so it cannot say how far the bar travelled.
    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        if (!_hasPrevious)
        {
            _previousHigh = high;
            _previousLow = low;
            _previousClose = close;
            _hasPrevious = true;
            HasInputs = true;
            return;
        }

        decimal trueRange = Math.Max(high - low, Math.Max(Math.Abs(high - _previousClose), Math.Abs(low - _previousClose)));
        _plusMovement.Add(Math.Abs(high - _previousLow));
        _minusMovement.Add(Math.Abs(low - _previousHigh));
        _trueRange.Add(trueRange);

        _previousHigh = high;
        _previousLow = low;
        _previousClose = close;

        if (_trueRange.Sum == 0m)
        {
            // A market that has not moved at all gives no range to divide by; the lines stay where they were.
            return;
        }

        Plus = _plusMovement.Sum / _trueRange.Sum;
        Minus = _minusMovement.Sum / _trueRange.Sum;
        IsInitialized = _trueRange.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _plusMovement.Clear();
        _minusMovement.Clear();
        _trueRange.Clear();
        _previousHigh = _previousLow = _previousClose = 0m;
        _hasPrevious = false;
        Plus = Minus = 0m;
    }
}
