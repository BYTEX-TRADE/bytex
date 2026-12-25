using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex indicator (Etienne Botes and Douglas Siepman): over the last <c>period</c> bar-to-bar transitions
/// (which takes <c>period + 1</c> bars), <c>PlusVi = sum(|high - previous low|) / sum(TR)</c> and
/// <c>MinusVi = sum(|low - previous high|) / sum(TR)</c>, with <c>TR</c> the true range against the previous close
/// and <c>Value</c> their spread <c>PlusVi - MinusVi</c>.
/// The first bar only supplies the previous high, low and close, so the ratios report <c>0</c> and
/// <c>IsInitialized</c> stays <c>false</c> until <c>period</c> transitions have arrived.
/// Because each movement is measured against the previous low or high while TR takes its largest leg,
/// either ratio can exceed 1. When every true range in a full window sums to zero (a flat market with no gaps),
/// both ratios and the spread report <c>0</c> rather than dividing by zero. Single-value, quote and trade updates
/// are refused because Vortex needs a bar's high and low.
/// </summary>
public sealed class VortexIndicator : Indicator
{
    /// <summary>Conventional window length, counted in transitions (bars minus one).</summary>
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _trueRanges;
    private readonly RollingWindow _positiveMovements;
    private readonly RollingWindow _negativeMovements;
    private decimal _previousHigh;
    private decimal _previousLow;
    private decimal _previousClose;
    private bool _hasPrevious;

    public VortexIndicator(int period = DefaultPeriod) : base(FormattableString.Invariant($"VORTEX({period})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _trueRanges = new RollingWindow(period);
        _positiveMovements = new RollingWindow(period);
        _negativeMovements = new RollingWindow(period);
    }

    public int Period => _trueRanges.Capacity;

    /// <summary>Positive Vortex ratio (+VI): summed positive movement divided by summed true range; 0 before warm-up finishes.</summary>
    public decimal PlusVi { get; private set; }

    /// <summary>Negative Vortex ratio (-VI): summed negative movement divided by summed true range; 0 before warm-up finishes.</summary>
    public decimal MinusVi { get; private set; }

    /// <summary>Net Vortex spread (<see cref="PlusVi"/> minus <see cref="MinusVi"/>); positive when +VI dominates.</summary>
    public decimal Value => PlusVi - MinusVi;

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
            PlusVi = 0m;
            MinusVi = 0m;
            IsInitialized = false;
            return;
        }

        decimal trueRange = Math.Max(high - low, Math.Max(Math.Abs(high - _previousClose), Math.Abs(low - _previousClose)));
        decimal positiveMovement = Math.Abs(high - _previousLow);
        decimal negativeMovement = Math.Abs(low - _previousHigh);

        _previousHigh = high;
        _previousLow = low;
        _previousClose = close;

        _trueRanges.Add(trueRange);
        _positiveMovements.Add(positiveMovement);
        _negativeMovements.Add(negativeMovement);

        if (!_trueRanges.IsFull)
        {
            PlusVi = 0m;
            MinusVi = 0m;
            IsInitialized = false;
            return;
        }

        // RollingWindow keeps a compensated sum, so evictions never leave rounding residue in the totals.
        decimal sumTr = _trueRanges.Sum;
        if (sumTr == 0m)
        {
            PlusVi = 0m;
            MinusVi = 0m;
        }
        else
        {
            PlusVi = _positiveMovements.Sum / sumTr;
            MinusVi = _negativeMovements.Sum / sumTr;
        }

        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Vortex is built from a bar's high, low and close, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) => throw new NotSupportedException("Vortex needs bars.");

    public override void Update(TradeTick tick) => throw new NotSupportedException("Vortex needs bars.");

    public override void Reset()
    {
        base.Reset();
        _trueRanges.Clear();
        _positiveMovements.Clear();
        _negativeMovements.Clear();
        _previousHigh = 0m;
        _previousLow = 0m;
        _previousClose = 0m;
        _hasPrevious = false;
        PlusVi = 0m;
        MinusVi = 0m;
    }
}