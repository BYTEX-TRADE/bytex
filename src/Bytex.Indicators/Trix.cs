using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// TRIX: the one-period percentage change of a triple-smoothed exponential
/// moving average. The input is smoothed by three EMAs of the same period in
/// series, each seeded with its first input the way the engine EMA seeds, and
/// the value is <c>100 * (third / previousThird - 1)</c> in percent.
/// </summary>
/// <remarks>
/// Warm-up: each stage needs <c>period</c> inputs of its own before it is the
/// average its name promises, so the first valid observation is input
/// <c>3 * period - 2</c> (input 2 for period 1, where the three stages are the
/// input itself and a previous value is still needed). Before that
/// <see cref="Indicator.IsInitialized"/> is false and <see cref="Value"/>
/// stays zero. When the previous third-stage value is exactly zero the
/// percentage change is undefined; the value reads zero for that bar rather
/// than dividing by zero, and the indicator stays initialized.
/// </remarks>
public sealed class Trix : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 15;

    private readonly ExponentialMovingAverage _first;
    private readonly ExponentialMovingAverage _second;
    private readonly ExponentialMovingAverage _third;
    private int _count;

    public Trix(int period = DefaultPeriod, PriceType priceType = PriceType.Last)
        : base($"TRIX({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _first = new ExponentialMovingAverage(period, priceType);
        _second = new ExponentialMovingAverage(period, priceType);
        _third = new ExponentialMovingAverage(period, priceType);
    }

    public int Period { get; }

    /// <summary>One-period percentage change of the triple EMA, in percent.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        decimal previousThird = _third.Value;
        bool hadPrevious = _count > 0;

        _first.UpdateRaw(value);
        _second.UpdateRaw(_first.Value);
        _third.UpdateRaw(_second.Value);

        _count++;
        HasInputs = true;

        int firstValid = Math.Max(2, 3 * Period - 2);
        if (_count >= firstValid)
        {
            Value = !hadPrevious || previousThird == 0m
                ? 0m
                : 100m * (_third.Value / previousThird - 1m);
            IsInitialized = true;
        }
    }

    public override void Reset()
    {
        base.Reset();
        _first.Reset();
        _second.Reset();
        _third.Reset();
        _count = 0;
        Value = 0m;
    }
}
