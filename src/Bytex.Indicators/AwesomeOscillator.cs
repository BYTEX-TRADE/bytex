using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Awesome Oscillator (Bill Williams): AO = SMA(fast) - SMA(slow) of the median
/// price (high + low) / 2, conventionally 5 and 34 bars.
///
/// Seeding: both averages are plain window averages, so there is no recursive
/// seed to settle. <see cref="Value"/> stays 0 and <see cref="Indicator.IsInitialized"/>
/// stays false until the slow window is full - bar <see cref="SlowPeriod"/> -
/// because a difference against a partly-filled slow average is not the
/// oscillator the definition names. From that bar on the value is exact.
/// </summary>
public sealed class AwesomeOscillator : Indicator
{
    public const int DefaultFastPeriod = 5;
    public const int DefaultSlowPeriod = 34;

    private readonly RollingWindow _fast;
    private readonly RollingWindow _slow;

    public AwesomeOscillator(int fastPeriod = DefaultFastPeriod, int slowPeriod = DefaultSlowPeriod)
        : base($"AO({fastPeriod},{slowPeriod})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        // A slow window no longer than the fast one measures nothing: equal
        // periods read a constant zero, inverted ones read the oscillator
        // backwards. Refuse both where the mistake was made.
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(slowPeriod, fastPeriod);
        _fast = new RollingWindow(fastPeriod);
        _slow = new RollingWindow(slowPeriod);
    }

    public int FastPeriod => _fast.Capacity;

    public int SlowPeriod => _slow.Capacity;

    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Add((bar.High.Value + bar.Low.Value) / 2m);

    /// <summary>
    /// Feeds a single value as the median price, for a caller with no bars: a
    /// quote or a trade has no range, so its price IS its median price.
    /// </summary>
    public override void UpdateRaw(decimal value) => Add(value);

    public override void Reset()
    {
        base.Reset();
        _fast.Clear();
        _slow.Clear();
        Value = 0m;
    }

    private void Add(decimal medianPrice)
    {
        _fast.Add(medianPrice);
        _slow.Add(medianPrice);
        HasInputs = true;
        if (!_slow.IsFull)
        {
            return;
        }

        Value = _fast.Average - _slow.Average;
        IsInitialized = true;
    }
}
