using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Vortex Indicator (Botes &amp; Siepman). VI+ and VI- compare the summed
/// upward/downward vortex movement with the summed true range over the
/// period; a VI+ cross above VI- signals an emerging uptrend.
/// </summary>
public sealed class VortexIndicator : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly Queue<decimal> _plusVm = new();
    private readonly Queue<decimal> _minusVm = new();
    private readonly Queue<decimal> _tr = new();
    private decimal _sumPlusVm;
    private decimal _sumMinusVm;
    private decimal _sumTr;
    private Bar? _previous;

    public VortexIndicator(int period = DefaultPeriod)
        : base($"Vortex({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
    }

    public int Period { get; }

    public decimal PlusVI { get; private set; }

    public decimal MinusVI { get; private set; }

    public decimal Value => PlusVI;

    protected override decimal UpdateRaw(decimal value) =>
        throw new NotSupportedException($"{Name} requires full bars; call Update(Bar).");

    public override void Update(Bar bar)
    {
        ArgumentNullException.ThrowIfNull(bar);
        HasInputs = true;

        if (_previous is not null)
        {
            var plusVm = Math.Abs(bar.High.Value - _previous.Low.Value);
            var minusVm = Math.Abs(bar.Low.Value - _previous.High.Value);
            var tr = Math.Max(
                bar.High.Value - bar.Low.Value,
                Math.Max(
                    Math.Abs(bar.High.Value - _previous.Close.Value),
                    Math.Abs(bar.Low.Value - _previous.Close.Value)));

            Enqueue(_plusVm, plusVm, ref _sumPlusVm);
            Enqueue(_minusVm, minusVm, ref _sumMinusVm);
            Enqueue(_tr, tr, ref _sumTr);

            if (_tr.Count == Period)
            {
                PlusVI = _sumTr == 0m ? 0m : _sumPlusVm / _sumTr;
                MinusVI = _sumTr == 0m ? 0m : _sumMinusVm / _sumTr;
                IsInitialized = true;
            }
        }

        _previous = bar;
    }

    public override void Reset()
    {
        base.Reset();
        _plusVm.Clear();
        _minusVm.Clear();
        _tr.Clear();
        _sumPlusVm = 0m;
        _sumMinusVm = 0m;
        _sumTr = 0m;
        _previous = null;
        PlusVI = 0m;
        MinusVI = 0m;
    }

    private void Enqueue(Queue<decimal> window, decimal value, ref decimal sum)
    {
        window.Enqueue(value);
        sum += value;
        if (window.Count > Period)
        {
            sum -= window.Dequeue();
        }
    }
}
