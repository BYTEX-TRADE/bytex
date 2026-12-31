using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Kaufman's Adaptive Moving Average. Efficiency is the absolute net change over the
/// lookback divided by the sum of absolute bar-to-bar changes. The smoothing constant
/// is the square of the interpolation between the slow and fast EMA constants. The
/// first published average is the mean of the first lookback prices; the first
/// efficiency update happens on the next input. A zero-length path has efficiency 0.
/// </summary>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    /// <summary>The efficiency lookback this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 10;

    /// <summary>The fast EMA period used to build the adaptive smoothing constant.</summary>
    public const int DefaultFastPeriod = 2;

    /// <summary>The slow EMA period used to build the adaptive smoothing constant.</summary>
    public const int DefaultSlowPeriod = 30;

    private readonly decimal[] _window;
    private readonly decimal _fastSc;
    private readonly decimal _slowSc;
    private int _count;
    private int _filled;

    public KaufmanAdaptiveMovingAverage(
        int period = DefaultPeriod,
        int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod,
        PriceType priceType = PriceType.Last)
        : base($"KAMA({period},{fastPeriod},{slowPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        if (fastPeriod >= slowPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(fastPeriod), fastPeriod, "Fast period must be less than slow period.");
        }

        Period = period;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _fastSc = 2m / (fastPeriod + 1m);
        _slowSc = 2m / (slowPeriod + 1m);
        _window = new decimal[period + 1];
    }

    public int Period { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    public decimal Value { get; private set; }

    /// <summary>Latest efficiency ratio in the range 0–1. Zero until the first efficiency update.</summary>
    public decimal Efficiency { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        HasInputs = true;
        _count++;

        if (_filled < _window.Length)
        {
            _window[_filled++] = value;
        }
        else
        {
            Array.Copy(_window, 1, _window, 0, _window.Length - 1);
            _window[^1] = value;
        }

        if (_count < Period)
        {
            return;
        }

        if (_count == Period)
        {
            decimal sum = 0m;
            for (int i = 0; i < Period; i++)
            {
                sum += _window[i];
            }

            Value = sum / Period;
            Efficiency = 0m;
            return;
        }

        decimal change = Math.Abs(_window[Period] - _window[0]);
        decimal volatility = 0m;
        for (int i = 1; i <= Period; i++)
        {
            volatility += Math.Abs(_window[i] - _window[i - 1]);
        }

        Efficiency = volatility == 0m ? 0m : change / volatility;
        decimal scaled = Efficiency * (_fastSc - _slowSc) + _slowSc;
        decimal smoothing = scaled * scaled;
        Value += smoothing * (value - Value);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_window);
        _count = 0;
        _filled = 0;
        Value = 0m;
        Efficiency = 0m;
    }
}
