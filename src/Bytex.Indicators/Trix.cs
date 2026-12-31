using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// TRIX: the one-period percentage change of a triple exponential moving average (Hutson, 1980s).
/// Three EMAs of the same period are chained (EMA1 of the price, EMA2 of EMA1, EMA3 of EMA2). Each EMA follows the
/// engine convention and is seeded with its first input, so no value is undefined. <see cref="Value"/> is
/// <c>100 * (EMA3_t / EMA3_{t-1} - 1)</c>.
/// </summary>
/// <remarks>
/// The first observation is reported on the second input, when a previous third-stage EMA exists. Until then
/// <see cref="Value"/> is 0 and <see cref="Indicator.IsInitialized"/> is false. If the previous third-stage EMA is
/// exactly zero the percentage change is undefined; the indicator then keeps its previous <see cref="Value"/>.
/// Because of the first-value seed, early values are defined but still settling; callers that want the triple EMA
/// to have seen a full period can wait until <see cref="Count"/> reaches <c>Period + 1</c>.
/// </remarks>
public sealed class Trix : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 15;

    private readonly ExponentialMovingAverage _ema1;
    private readonly ExponentialMovingAverage _ema2;
    private readonly ExponentialMovingAverage _ema3;
    private decimal _previousEma3;
    private bool _hasPreviousEma3;

    public Trix(int period, PriceType priceType = PriceType.Last)
        : base($"TRIX({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _ema1 = new ExponentialMovingAverage(period);
        _ema2 = new ExponentialMovingAverage(period);
        _ema3 = new ExponentialMovingAverage(period);
    }

    public int Period { get; }

    /// <summary>Number of inputs received.</summary>
    public int Count { get; private set; }

    /// <summary>One-period percentage change of the third EMA.</summary>
    public decimal Value { get; private set; }

    /// <summary>The current third-stage EMA, exposed for inspection and tests.</summary>
    public decimal TripleEma => _ema3.Value;

    public override void UpdateRaw(decimal value)
    {
        if (_ema3.HasInputs)
        {
            _previousEma3 = _ema3.Value;
            _hasPreviousEma3 = true;
        }

        _ema1.UpdateRaw(value);
        _ema2.UpdateRaw(_ema1.Value);
        _ema3.UpdateRaw(_ema2.Value);
        HasInputs = true;
        Count++;

        if (_hasPreviousEma3 && _previousEma3 != 0m)
        {
            Value = (_ema3.Value - _previousEma3) / _previousEma3 * Scales.Percent;
            IsInitialized = true;
        }
    }

    public override void Reset()
    {
        base.Reset();
        _ema1.Reset();
        _ema2.Reset();
        _ema3.Reset();
        _previousEma3 = 0m;
        _hasPreviousEma3 = false;
        Value = 0m;
        Count = 0;
    }
}
