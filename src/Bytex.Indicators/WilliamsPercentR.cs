using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R (WILLR): where the latest close sits inside the trailing
/// period-bar high/low range, scaled to [-100, 0].
/// %R = -100 * (highest high - close) / (highest high - lowest low).
/// A close at the highest high reads 0; a close at the lowest low reads -100.
/// A flat window (highest high == lowest low) reads -50 by convention.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private readonly Queue<(decimal High, decimal Low)> _window = new();

    public WilliamsPercentR(int period = DefaultPeriod)
        : base($"WILLR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
    }

    public int Period => _period;

    public decimal Value { get; private set; }

    public override void Update(Bar bar) =>
        Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        _window.Enqueue((high, low));
        if (_window.Count > _period)
        {
            _window.Dequeue();
        }

        HasInputs = true;
        IsInitialized = _window.Count >= _period;
        if (!IsInitialized)
        {
            return;
        }

        decimal highest = decimal.MinValue;
        decimal lowest = decimal.MaxValue;
        foreach ((decimal windowHigh, decimal windowLow) in _window)
        {
            highest = Math.Max(highest, windowHigh);
            lowest = Math.Min(lowest, windowLow);
        }

        decimal range = highest - lowest;
        Value = range == 0m ? -50m : -100m * (highest - close) / range;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        Value = 0m;
    }
}
