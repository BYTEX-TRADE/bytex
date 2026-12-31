using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Triple exponential moving average (TEMA): <c>3 * EMA1 - 3 * EMA2 + EMA3</c>, where each
/// stage smooths the preceding stage with the same period. The combination cancels most of
/// the lag a single EMA carries, at the cost of overshooting sharp turns.
/// </summary>
/// <remarks>
/// Each stage is an <see cref="ExponentialMovingAverage"/> seeded with its first input, the
/// same convention as <see cref="DoubleExponentialMovingAverage"/>, so a constant series
/// reads as that constant from the first bar and period 1 reproduces every input price.
/// <see cref="Indicator.IsInitialized"/> turns true once the third stage has seen
/// <see cref="MovingAverage.Period"/> inputs; the value is still settling for some bars
/// after that, because the later stages were seeded from a first stage that had not filled.
/// </remarks>
public sealed class TripleExponentialMovingAverage : MovingAverage
{
    private readonly ExponentialMovingAverage _ema1;
    private readonly ExponentialMovingAverage _ema2;
    private readonly ExponentialMovingAverage _ema3;

    public TripleExponentialMovingAverage(int period, PriceType priceType = PriceType.Last)
        : base("TEMA", period, priceType)
    {
        _ema1 = new ExponentialMovingAverage(period);
        _ema2 = new ExponentialMovingAverage(period);
        _ema3 = new ExponentialMovingAverage(period);
    }

    public override void UpdateRaw(decimal value)
    {
        _ema1.UpdateRaw(value);
        _ema2.UpdateRaw(_ema1.Value);
        _ema3.UpdateRaw(_ema2.Value);
        Value = 3m * _ema1.Value - 3m * _ema2.Value + _ema3.Value;
        HasInputs = true;
        Count++;
        IsInitialized = _ema3.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _ema1.Reset();
        _ema2.Reset();
        _ema3.Reset();
    }
}
