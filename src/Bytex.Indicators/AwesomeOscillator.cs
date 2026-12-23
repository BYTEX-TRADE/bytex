using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Awesome Oscillator (Bill Williams): the difference between a fast and a slow simple moving average of the bar
/// midpoint (<c>(High + Low) / 2</c>), conventionally 5 and 34 bars.
///
/// <para>
/// It needs each bar's high and low to compute the midpoint, so a single value, quote, or trade cannot feed it.
/// </para>
/// </summary>
public sealed class AwesomeOscillator : Indicator
{
    /// <summary>The conventional fast midpoint window length.</summary>
    public const int DefaultFastPeriod = 5;

    /// <summary>The conventional slow midpoint window length.</summary>
    public const int DefaultSlowPeriod = 34;

    private readonly SimpleMovingAverage _fast;
    private readonly SimpleMovingAverage _slow;

    public AwesomeOscillator(int fastPeriod = DefaultFastPeriod, int slowPeriod = DefaultSlowPeriod)
        : base($"AO({fastPeriod},{slowPeriod})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(slowPeriod, fastPeriod);
        _fast = new SimpleMovingAverage(fastPeriod);
        _slow = new SimpleMovingAverage(slowPeriod);
    }

    public int FastPeriod => _fast.Period;

    public int SlowPeriod => _slow.Period;

    /// <summary>Fast midpoint SMA minus slow midpoint SMA.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal median = (bar.High.Value + bar.Low.Value) / 2m;
        _fast.UpdateRaw(median);
        _slow.UpdateRaw(median);
        HasInputs = true;

        if (!_slow.IsInitialized)
        {
            return;
        }

        Value = _fast.Value - _slow.Value;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Awesome Oscillator is built from each bar's high and low midpoint, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Awesome Oscillator needs bars.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Awesome Oscillator needs bars.");

    public override void Reset()
    {
        base.Reset();
        _fast.Reset();
        _slow.Reset();
        Value = 0m;
    }
}
