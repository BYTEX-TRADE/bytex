namespace Bytex.Community.IFP;

public enum ImpulseDirection { Bullish, Bearish }

public sealed record FibonacciImpulse(ImpulseDirection Direction, ConfirmedFractal Origin, ConfirmedFractal End)
{
    public decimal Range => Math.Abs(End.Price - Origin.Price);
    public decimal ZoneLow => Direction == ImpulseDirection.Bullish ? End.Price - Range * 0.786m : End.Price + Range * 0.618m;
    public decimal ZoneHigh => Direction == ImpulseDirection.Bullish ? End.Price - Range * 0.618m : End.Price + Range * 0.786m;

    public bool IsInvalidatedBy(ConfirmedFractal swing) => Direction == ImpulseDirection.Bullish
        ? swing.Kind == FractalKind.Low && swing.CandleIndex > End.CandleIndex && swing.Price < Origin.Price
        : swing.Kind == FractalKind.High && swing.CandleIndex > End.CandleIndex && swing.Price > Origin.Price;
}

/// <summary>Builds impulses from adjacent confirmed opposing swings; latest same-kind swing supersedes its predecessor.</summary>
public sealed class FibonacciImpulseTracker
{
    private readonly List<ConfirmedFractal> _swings = [];
    public FibonacciImpulse? Current { get; private set; }

    public FibonacciImpulse? Add(ConfirmedFractal swing)
    {
        if (_swings.Count > 0 && swing.CandleIndex <= _swings[^1].CandleIndex) return Current;
        _swings.Add(swing);
        if (Current is not null && Current.IsInvalidatedBy(swing)) Current = null;
        if (_swings.Count < 2) return Current;
        ConfirmedFractal a = _swings[^2], b = _swings[^1];
        if (a.Kind == FractalKind.Low && b.Kind == FractalKind.High && b.Price > a.Price)
            Current = new(ImpulseDirection.Bullish, a, b);
        else if (a.Kind == FractalKind.High && b.Kind == FractalKind.Low && b.Price < a.Price)
            Current = new(ImpulseDirection.Bearish, a, b);
        return Current;
    }
}
