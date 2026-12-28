using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>Rolling positive and negative Vortex ratios over consecutive bar pairs.</summary>
public sealed class Vortex : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly (decimal Plus, decimal Minus, decimal Range)[] _window;
    private int _next;
    private decimal _high, _low, _close;
    private decimal _plus, _minus, _range;

    public Vortex(int period = DefaultPeriod) : base($"VORTEX({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _window = new (decimal, decimal, decimal)[period];
    }

    public decimal Plus { get; private set; }
    public decimal Minus { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        if (HasInputs)
        {
            var outgoing = _window[_next];
            decimal plus = Math.Abs(high - _low);
            decimal minus = Math.Abs(low - _high);
            decimal range = Math.Max(high, _close) - Math.Min(low, _close);
            _plus = _plus - outgoing.Plus + plus;
            _minus = _minus - outgoing.Minus + minus;
            _range = _range - outgoing.Range + range;
            _window[_next] = (plus, minus, range);
            _next = (_next + 1) % _window.Length;
            IsInitialized |= _next == 0;
            Plus = _range == 0m ? 0m : _plus / _range;
            Minus = _range == 0m ? 0m : _minus / _range;
        }

        (_high, _low, _close) = (high, low, close);
        HasInputs = true;
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_window);
        _next = 0;
        _high = _low = _close = _plus = _minus = _range = Plus = Minus = 0m;
    }
}
