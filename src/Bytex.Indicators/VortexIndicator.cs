using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Vortex Indicator (+VI and -VI) measuring directional trend movement relative to true range.
/// </summary>
public sealed class VortexIndicator : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _plusVm;
    private readonly RollingWindow _minusVm;
    private readonly RollingWindow _trueRange;
    private decimal _lastHigh;
    private decimal _lastLow;
    private decimal _lastClose;

    public VortexIndicator(int period = DefaultPeriod)
        : base($"VORTEX({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _plusVm = new RollingWindow(period);
        _minusVm = new RollingWindow(period);
        _trueRange = new RollingWindow(period);
    }

    /// <summary>Positive vortex ratio: sum(+VM) / sum(TR) over the period.</summary>
    public decimal PlusVi { get; private set; }

    /// <summary>Negative vortex ratio: sum(-VM) / sum(TR) over the period.</summary>
    public decimal MinusVi { get; private set; }

    /// <summary>Directional spread (+VI minus -VI).</summary>
    public decimal Value => PlusVi - MinusVi;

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

        decimal plusVm = Math.Abs(high - _lastLow);
        decimal minusVm = Math.Abs(low - _lastHigh);
        decimal tr = Math.Max(high - low, Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose)));

        _lastHigh = high;
        _lastLow = low;
        _lastClose = close;

        _plusVm.Add(plusVm);
        _minusVm.Add(minusVm);
        _trueRange.Add(tr);

        if (!_trueRange.IsFull)
        {
            return;
        }

        decimal sumTr = _trueRange.Sum;
        if (sumTr == 0m)
        {
            PlusVi = 0m;
            MinusVi = 0m;
        }
        else
        {
            PlusVi = _plusVm.Sum / sumTr;
            MinusVi = _minusVm.Sum / sumTr;
        }

        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _plusVm.Clear();
        _minusVm.Clear();
        _trueRange.Clear();
        _lastHigh = _lastLow = _lastClose = 0m;
        PlusVi = MinusVi = 0m;
    }
}
