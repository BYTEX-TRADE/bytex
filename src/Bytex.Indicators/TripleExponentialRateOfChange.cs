using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Triple exponential rate of change: the one-bar rate of change of an exponential average of an exponential
/// average of an exponential average (TRIX).
///
/// <para>
/// Smoothing the price three times removes the whipsaw that makes a plain rate of change noisy, so what is left
/// is the direction of the trend rather than the last tick. Each stage is an EMA with the same period and the
/// conventional constant 2 / (period + 1); each stage is seeded with the mean of its first <see cref="Period"/>
/// inputs, so the value expresses what the smoothed series did, not what the first few raw prices did.
/// </para>
///
/// <para>
/// The first value arrives on input 3 * <see cref="Period"/> + 1: <see cref="Period"/> inputs seed the first
/// average, <see cref="Period"/> more its values seed the second, <see cref="Period"/> more its values seed the
/// third, and one more is needed before the third average has a previous value to compare against.
/// </para>
/// </summary>
public sealed class TripleExponentialRateOfChange : Indicator
{
    public const int DefaultPeriod = 15;

    private readonly decimal _alpha;
    private decimal _seed1;
    private decimal _seed2;
    private decimal _seed3;
    private int _seeds1;
    private int _seeds2;
    private int _seeds3;
    private bool _ema1Ready;
    private bool _ema2Ready;
    private bool _ema3Ready;
    private decimal _ema1;
    private decimal _ema2;
    private decimal _ema3;
    private decimal _previousEma3;

    public TripleExponentialRateOfChange(int period = DefaultPeriod, PriceType priceType = PriceType.Last)
        : base($"TRIX({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _alpha = 2m / (period + 1);
    }

    /// <summary>Inputs per smoothing stage.</summary>
    public int Period { get; }

    /// <summary>Percent change of the triple-smoothed price over the last input.</summary>
    public decimal Value { get; private set; }

    /// <summary>Inputs seen, so a caller can tell a warm-up zero from a flat one.</summary>
    public int Count { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        Count++;
        HasInputs = true;

        if (!_ema1Ready)
        {
            _seed1 += value;
            if (++_seeds1 == Period)
            {
                _ema1 = _seed1 / Period;
                _ema1Ready = true;
            }

            return;
        }

        _ema1 = (_alpha * value) + ((1m - _alpha) * _ema1);
        FeedSecond(_ema1);
    }

    public override void Reset()
    {
        base.Reset();
        _seed1 = 0m;
        _seed2 = 0m;
        _seed3 = 0m;
        _seeds1 = 0;
        _seeds2 = 0;
        _seeds3 = 0;
        _ema1Ready = false;
        _ema2Ready = false;
        _ema3Ready = false;
        _ema1 = 0m;
        _ema2 = 0m;
        _ema3 = 0m;
        _previousEma3 = 0m;
        Value = 0m;
        Count = 0;
    }

    private void FeedSecond(decimal first)
    {
        if (!_ema2Ready)
        {
            _seed2 += first;
            if (++_seeds2 == Period)
            {
                _ema2 = _seed2 / Period;
                _ema2Ready = true;
            }

            return;
        }

        _ema2 = (_alpha * first) + ((1m - _alpha) * _ema2);
        FeedThird(_ema2);
    }

    private void FeedThird(decimal second)
    {
        if (!_ema3Ready)
        {
            _seed3 += second;
            if (++_seeds3 == Period)
            {
                _ema3 = _seed3 / Period;
                _previousEma3 = _ema3;
                _ema3Ready = true;
            }

            return;
        }

        _ema3 = (_alpha * second) + ((1m - _alpha) * _ema3);

        // A triple average sitting at zero has no base to measure a change against. Zero is the only honest answer
        // there, and a price series cannot reach it.
        Value = _previousEma3 == 0m ? 0m : ((_ema3 - _previousEma3) / _previousEma3) * 100m;
        _previousEma3 = _ema3;
        IsInitialized = true;
    }
}