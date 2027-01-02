using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// One-step percentage change of three successive exponential moving averages of the same period.
/// Every stage is seeded with the first input, as the engine's EMA is.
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

    /// <summary>Percentage change; 12.5 means a 12.5% increase.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        // Preview every stage first so that an overflow leaves the indicator unchanged.
        decimal first = _ema1.Preview(value);
        decimal second = _ema2.Preview(first);
        decimal third = _ema3.Preview(second);
        decimal previous = _ema3.Value;

        // The third average itself must have warmed up on the previous input as well.
        bool ready = _ema3.IsInitialized && previous != 0m;
        decimal next = 0m;
        if (ready)
        {
            try
            {
                next = (third - previous) / previous * 100m;
            }
            catch (OverflowException)
            {
                // Opposite extremes can overflow the difference while their ratio still fits.
                next = (third / previous - 1m) * 100m;
            }
        }

        _ema1.Commit(first);
        _ema2.Commit(second);
        _ema3.Commit(third);
        Value = next;
        HasInputs = true;
        IsInitialized = ready;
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
