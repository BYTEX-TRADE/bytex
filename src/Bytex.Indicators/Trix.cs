using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// TRIX: the one-period percentage change of a triple exponential moving average, in percent.
///
/// <para>
/// Three EMAs of the same period are chained, each one smoothing the output of the one before, and the value is
/// <c>100 * (ema3 / previousEma3 - 1)</c>. Every stage uses the engine EMA, which is seeded with its first input,
/// so the third stage exists from the first input and the first rate of change can be taken on the second.
/// </para>
///
/// <para>
/// <see cref="Indicator.IsInitialized"/> waits for two things: every stage has seen <c>period</c> inputs, which is the
/// engine's rule for an EMA, and a previous third-stage value that is not zero, because a percentage change from zero
/// is undefined. Until then <see cref="Value"/> is zero. Once initialized, a later zero previous value leaves the last
/// defined value in place rather than inventing one.
/// </para>
/// </summary>
public sealed class Trix : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 15;

    private readonly ExponentialMovingAverage _ema1;
    private readonly ExponentialMovingAverage _ema2;
    private readonly ExponentialMovingAverage _ema3;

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

    /// <summary>The one-period percentage change of the triple EMA, in percent.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _ema1.UpdateRaw(value);
        _ema2.UpdateRaw(_ema1.Value);

        decimal before = _ema3.Value;
        bool hadBefore = _ema3.HasInputs;
        _ema3.UpdateRaw(_ema2.Value);
        HasInputs = true;

        if (hadBefore && before != 0m)
        {
            // A defined change: report it once every stage has warmed up, and keep reporting it afterwards.
            if (_ema3.IsInitialized || IsInitialized)
            {
                Value = (_ema3.Value - before) / before * Scales.Percent;
                IsInitialized = true;
            }
        }
    }

    public override void Reset()
    {
        base.Reset();
        _ema1.Reset();
        _ema2.Reset();
        _ema3.Reset();
        Value = 0m;
    }
}
