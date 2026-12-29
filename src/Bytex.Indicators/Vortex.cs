using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex Indicator (Botes &amp; Siepman): over the last <c>period</c> bar-to-bar
/// transitions, the summed positive directional movement
/// <c>|high - previous low|</c> and negative movement
/// <c>|low - previous high|</c>, each divided by the summed true range over the
/// same transitions. True range includes the previous close.
/// </summary>
/// <remarks>
/// Warm-up: the first bar only seeds the previous values, so
/// <see cref="Indicator.IsInitialized"/> turns true after <c>period</c>
/// transitions, i.e. on bar <c>period + 1</c>. Before that, <see cref="Plus"/>
/// and <see cref="Minus"/> report the partial sums divided by the partial true
/// range. A window whose true ranges sum to zero (every bar identical) reports
/// both lines as zero rather than dividing by zero.
/// </remarks>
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
        Period = period;
        _plusMovement = new RollingWindow(period);
        _minusMovement = new RollingWindow(period);
        _trueRange = new RollingWindow(period);
    }

    public int Period { get; }

    /// <summary>Positive vortex line: summed |high - previous low| over summed true range.</summary>
    public decimal Plus { get; private set; }

    /// <summary>Negative vortex line: summed |low - previous high| over summed true range.</summary>
    public decimal Minus { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        if (!HasInputs)
        {
            _lastHigh = high;
            _lastLow = low;
            _lastClose = close;
            HasInputs = true;
            return;
        }

        decimal plus = Math.Abs(high - _lastLow);
        decimal minus = Math.Abs(low - _lastHigh);
        decimal trueRange = Math.Max(
            high - low,
            Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose)));

        _lastHigh = high;
        _lastLow = low;
        _lastClose = close;

        _plusMovement.Add(plus);
        _minusMovement.Add(minus);
        _trueRange.Add(trueRange);

        decimal rangeSum = _trueRange.Sum;
        Plus = rangeSum == 0m ? 0m : _plusMovement.Sum / rangeSum;
        Minus = rangeSum == 0m ? 0m : _minusMovement.Sum / rangeSum;
        IsInitialized = _trueRange.Count >= Period;
    }

    public override void Reset()
    {
        base.Reset();
        _plusMovement.Clear();
        _minusMovement.Clear();
        _trueRange.Clear();
        _lastHigh = 0m;
        _lastLow = 0m;
        _lastClose = 0m;
        Plus = 0m;
        Minus = 0m;
    }
}
