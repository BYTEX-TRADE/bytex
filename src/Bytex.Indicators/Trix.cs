using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// TRIX: the one-bar percentage change of a triple-smoothed EMA.
/// </summary>
/// <remarks>
/// TRIX = 100 × (EMA3_t / EMA3_{t-1} − 1), where EMA3 is EMA(EMA(EMA(close, period), period), period) with the
/// engine's first-value EMA seed. The first third-stage value is only the seed the next one is compared with, so
/// the first valid observation is the bar on which the third EMA has seen <c>period</c> inputs and a previous
/// third-stage value other than zero exists; before that, and whenever that previous value is zero (the ratio is
/// undefined), the indicator reports zero and stays uninitialized.
/// </remarks>
public sealed class Trix : Indicator
{
    /// <summary>The period TRIX is conventionally used with.</summary>
    public const int DefaultPeriod = 15;

    private readonly ExponentialMovingAverage _ema1;
    private readonly ExponentialMovingAverage _ema2;
    private readonly ExponentialMovingAverage _ema3;
    private decimal _previous;

    public Trix(int period, PriceType priceType = PriceType.Last)
        : base($"TRIX({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _ema1 = new ExponentialMovingAverage(period);
        _ema2 = new ExponentialMovingAverage(period);
        _ema3 = new ExponentialMovingAverage(period);
    }

    /// <summary>Value in percent: the change of the triple-smoothed EMA against its previous value.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _ema1.UpdateRaw(value);
        _ema2.UpdateRaw(_ema1.Value);
        _ema3.UpdateRaw(_ema2.Value);

        IsInitialized = _ema3.IsInitialized && _previous != 0m;
        Value = IsInitialized ? (_ema3.Value - _previous) / _previous * Scales.Percent : 0m;
        _previous = _ema3.Value;
        HasInputs = true;
    }

    public override void Reset()
    {
        base.Reset();
        _ema1.Reset();
        _ema2.Reset();
        _ema3.Reset();
        _previous = 0m;
        Value = 0m;
    }
}
