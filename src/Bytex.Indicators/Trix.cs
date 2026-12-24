using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// TRIX: the one-period percentage change of a triple exponential moving average.
///
/// <para>
/// Three exponential moving averages of the same period are chained, each smoothing the output of the one before
/// it, and each follows the engine's EMA convention of seeding with its first input. <see cref="Value"/> is
/// <c>100 × (EMA3[t] / EMA3[t − 1] − 1)</c>.
/// </para>
///
/// <para>
/// The first value exists on the second input, because one previous triple EMA is needed. <see cref="Indicator.IsInitialized"/>
/// is raised on input <c>period + 1</c>: the third stage has then seen <c>period</c> inputs, the engine's rule for an
/// EMA built from other averages, and one earlier triple EMA is available to compare against.
/// </para>
///
/// <para>
/// A previous triple EMA of zero leaves the percentage change undefined. The indicator then reports 0 and stays
/// uninitialized until the previous value is no longer zero, the same convention <see cref="RateOfChange"/> uses.
/// </para>
/// </summary>
public sealed class Trix : Indicator
{
    /// <summary>The period TRIX is conventionally used with.</summary>
    public const int DefaultPeriod = 15;

    private readonly ExponentialMovingAverage _ema1;
    private readonly ExponentialMovingAverage _ema2;
    private readonly ExponentialMovingAverage _ema3;
    private decimal _previous;
    private bool _hasPrevious;
    private int _count;

    public Trix(int period = DefaultPeriod, PriceType priceType = PriceType.Last)
        : base($"TRIX({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _ema1 = new ExponentialMovingAverage(period);
        _ema2 = new ExponentialMovingAverage(period);
        _ema3 = new ExponentialMovingAverage(period);
    }

    public int Period { get; }

    /// <summary>The one-period percentage change of the triple EMA.</summary>
    public decimal Value { get; private set; }

    /// <summary>The current value of the third exponential moving average.</summary>
    public decimal TripleEma { get; private set; }

    /// <summary>The number of inputs received since construction or the last reset.</summary>
    public int Count => _count;

    public override void UpdateRaw(decimal value)
    {
        _ema1.UpdateRaw(value);
        _ema2.UpdateRaw(_ema1.Value);
        _ema3.UpdateRaw(_ema2.Value);
        decimal triple = _ema3.Value;
        TripleEma = triple;
        HasInputs = true;
        _count++;

        if (_hasPrevious && _previous != 0m)
        {
            Value = (triple - _previous) / _previous * Scales.Percent;
            IsInitialized = _count >= Period + 1;
        }
        else
        {
            Value = 0m;
            IsInitialized = false;
        }

        _previous = triple;
        _hasPrevious = true;
    }

    public override void Reset()
    {
        base.Reset();
        _ema1.Reset();
        _ema2.Reset();
        _ema3.Reset();
        _previous = 0m;
        _hasPrevious = false;
        _count = 0;
        Value = 0m;
        TripleEma = 0m;
    }
}
