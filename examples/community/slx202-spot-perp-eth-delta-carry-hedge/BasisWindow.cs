using Bytex.Indicators;

namespace Slx202.DeltaCarry;

/// <summary>Inputs to the next decision, in basis points except for the hourly RMS return.</summary>
internal readonly record struct Regime(decimal Fair, decimal Dispersion, decimal Rms);

internal sealed class BasisWindow
{
    private readonly Queue<decimal> _basis = new(72);
    private readonly Queue<decimal> _squared = new(24);
    private decimal _last;

    public Regime? Prior()
    {
        if (_basis.Count < 72 || _squared.Count < 24)
        {
            return null;
        }

        decimal mean = _basis.Average();
        decimal variance = _basis.Average(b => (b - mean) * (b - mean));
        return new Regime(mean, DecimalMath.Sqrt(variance), DecimalMath.Sqrt(_squared.Average()));
    }

    public void Observe(decimal spot, decimal premium)
    {
        if (_basis.Count == 72)
        {
            _basis.Dequeue();
        }

        _basis.Enqueue(premium);
        if (_last != 0m)
        {
            if (_squared.Count == 24)
            {
                _squared.Dequeue();
            }

            decimal change = spot / _last - 1m;
            _squared.Enqueue(change * change);
        }

        _last = spot;
    }
}
