using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// TRIX: the one-period percentage change of the third of three successive EMAs of equal period.
/// </summary>
/// <remarks>
/// Each EMA uses the engine seed: alpha = 2 / (period + 1), started from the first observation.
/// The three averages are fed from the first input, the same cascade <see cref="DoubleExponentialMovingAverage"/>
/// uses. <see cref="Indicator.IsInitialized"/> rises on input <c>period + 1</c>: the third EMA has then
/// seen <c>period</c> observations, and TRIX needs a previous third-stage value to compare with.
/// When that previous value is zero the percentage is undefined; <see cref="Value"/> stays 0 and
/// <see cref="Indicator.IsInitialized"/> stays false, matching <see cref="RateOfChange"/>.
/// </remarks>
public sealed class Trix : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 15;

    private readonly ExponentialMovingAverage _ema1;
    private readonly ExponentialMovingAverage _ema2;
    private readonly ExponentialMovingAverage _ema3;
    private decimal _previous;

    /// <summary>
    /// Creates a TRIX of the given period.
    /// </summary>
    /// <param name="period">The shared EMA period. Must be at least 1.</param>
    /// <param name="priceType">The quote side used when a quote is the input.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="period"/> is less than 1.</exception>
    public Trix(int period = DefaultPeriod, PriceType priceType = PriceType.Last)
        : base($"TRIX({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _ema1 = new ExponentialMovingAverage(period);
        _ema2 = new ExponentialMovingAverage(period);
        _ema3 = new ExponentialMovingAverage(period);
    }

    /// <summary>The shared period of the three EMAs.</summary>
    public int Period { get; }

    /// <summary>The one-period percentage change of the third EMA.</summary>
    public decimal Value { get; private set; }

    /// <inheritdoc />
    public override void UpdateRaw(decimal value)
    {
        decimal first = _ema1.Preview(value);
        decimal second = _ema2.Preview(first);
        decimal third = _ema3.Preview(second);
        _ema1.Commit(first);
        _ema2.Commit(second);
        _ema3.Commit(third);
        HasInputs = true;

        // The third EMA is filled after `period` inputs. TRIX then needs one further input so the
        // comparison is between two filled third-stage values.
        if (_ema3.Count < Period + 1)
        {
            _previous = third;
            Value = 0m;
            IsInitialized = false;
            return;
        }

        // (EMA3[t] / 0) is undefined. RateOfChange refuses a zero base the same way: no throw,
        // no invented percentage, and the flag stays down until a later bar has a usable previous.
        if (_previous == 0m)
        {
            _previous = third;
            Value = 0m;
            IsInitialized = false;
            return;
        }

        Value = (third - _previous) / _previous * Scales.Percent;
        _previous = third;
        IsInitialized = true;
    }

    /// <inheritdoc />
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
