using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex indicator: two lines that compare how far the bar reached in each direction with how much ground the bar
/// covered (VI+ and VI−, the "vortex" of directional movement).
///
/// <para>
/// Over the window: VI+ is the sum of |high − previous low| divided by the sum of true range, and VI− is the sum of
/// |low − previous high| divided by the sum of true range. A bar that keeps pushing up keeps VI+ above VI−; the
/// crossing is the signal, which is why both are exposed rather than their difference alone.
/// </para>
///
/// <para>
/// The first bar has no predecessor, so its directional movements are zero and its true range is just high − low; the
/// lines are reported once the window has <see cref="Period"/> bars. A window with no range at all (a price that did
/// not move) reports zero on both lines rather than dividing by zero. <see cref="UpdateRaw"/> treats the single price
/// as a bar with no range, the same convention <see cref="AverageTrueRange"/> uses.
/// </para>
/// </summary>
public sealed class VortexIndicator : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _trueRange;
    private readonly RollingWindow _plus;
    private readonly RollingWindow _minus;
    private decimal _previousHigh;
    private decimal _previousLow;
    private decimal _previousClose;

    public VortexIndicator(int period = DefaultPeriod)
        : base($"VORTEX({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _trueRange = new RollingWindow(period);
        _plus = new RollingWindow(period);
        _minus = new RollingWindow(period);
    }

    public int Period => _trueRange.Capacity;

    /// <summary>The positive line: upward reach over true range, 0 to 1 and above.</summary>
    public decimal ViPlus { get; private set; }

    /// <summary>The negative line: downward reach over true range, 0 to 1 and above.</summary>
    public decimal ViMinus { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        decimal trueRange = high - low;
        decimal upward = 0m;
        decimal downward = 0m;

        if (HasInputs)
        {
            trueRange = Math.Max(trueRange, Math.Max(Math.Abs(high - _previousClose), Math.Abs(low - _previousClose)));
            upward = Math.Abs(high - _previousLow);
            downward = Math.Abs(low - _previousHigh);
        }

        _previousHigh = high;
        _previousLow = low;
        _previousClose = close;
        HasInputs = true;

        _trueRange.Add(trueRange);
        _plus.Add(upward);
        _minus.Add(downward);

        if (!_trueRange.IsFull)
        {
            return;
        }

        ViPlus = _trueRange.Sum == 0m ? 0m : _plus.Sum / _trueRange.Sum;
        ViMinus = _trueRange.Sum == 0m ? 0m : _minus.Sum / _trueRange.Sum;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _trueRange.Clear();
        _plus.Clear();
        _minus.Clear();
        _previousHigh = 0m;
        _previousLow = 0m;
        _previousClose = 0m;
        ViPlus = 0m;
        ViMinus = 0m;
    }
}