using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex indicator (Botes &amp; Siepman, 2010): two lines comparing how far each bar reaches
/// beyond the previous bar's opposite extreme with how far it ranges in total.
///
/// <para>
/// Over the last <see cref="Period"/> bar-to-bar transitions, <see cref="Plus"/> is
/// sum(|high - previous low|) / sum(true range) and <see cref="Minus"/> is
/// sum(|low - previous high|) / sum(true range). True range includes the previous close,
/// so a gap counts toward the denominator. A rising market stretches the plus line above
/// the minus line; the crossing of the two is the textbook signal.
/// </para>
///
/// <para>
/// The first bar only seeds the previous extremes, so the indicator initializes on bar
/// Period + 1. When every bar in the window is flat at one price the summed true range is
/// zero and both lines read 0: there was no movement in either direction to report, and
/// neither line claims a trend. All arithmetic is decimal.
/// </para>
/// </summary>
public sealed class VortexIndicator : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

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
        _plusMovement = new RollingWindow(period);
        _minusMovement = new RollingWindow(period);
        _trueRange = new RollingWindow(period);
    }

    public int Period => _trueRange.Capacity;

    /// <summary>Positive vortex line (VI+): upward reach per unit of true range.</summary>
    public decimal Plus { get; private set; }

    /// <summary>Negative vortex line (VI-): downward reach per unit of true range.</summary>
    public decimal Minus { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public void Update(decimal high, decimal low, decimal close)
    {
        HasInputs = true;

        if (!_hasPrevious)
        {
            _previousHigh = high;
            _previousLow = low;
            _previousClose = close;
            _hasPrevious = true;
            return;
        }

        decimal trueRange = Math.Max(
            high - low,
            Math.Max(Math.Abs(high - _previousClose), Math.Abs(low - _previousClose)));

        // Prepare every window before committing any of them, so an overflow in one
        // sum cannot leave the other two a bar ahead.
        var plus = _plusMovement.Prepare(Math.Abs(high - _previousLow));
        var minus = _minusMovement.Prepare(Math.Abs(low - _previousHigh));
        var range = _trueRange.Prepare(trueRange);
        plus.Commit();
        minus.Commit();
        range.Commit();

        _previousHigh = high;
        _previousLow = low;
        _previousClose = close;

        if (!_trueRange.IsFull)
        {
            return;
        }

        decimal totalRange = _trueRange.Sum;
        Plus = totalRange == 0m ? 0m : _plusMovement.Sum / totalRange;
        Minus = totalRange == 0m ? 0m : _minusMovement.Sum / totalRange;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("The vortex indicator is built from the high, low and close of a bar, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("The vortex indicator needs bars.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("The vortex indicator needs bars.");

    public override void Reset()
    {
        base.Reset();
        _plusMovement.Clear();
        _minusMovement.Clear();
        _trueRange.Clear();
        _previousHigh = 0m;
        _previousLow = 0m;
        _previousClose = 0m;
        _hasPrevious = false;
        Plus = 0m;
        Minus = 0m;
    }
}
