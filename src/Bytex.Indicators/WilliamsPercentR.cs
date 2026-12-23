using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R: where the close sits inside the recent high-low range, on a
/// -100 to 0 scale. 0 means the close is at the highest high of the window,
/// -100 means it is at the lowest low. A flat window reads -50.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;

    public WilliamsPercentR(int period = DefaultPeriod)
        : base($"WILLR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period => _period;

    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value) => UpdateBar(value, value, value);

    public override void Update(Bar bar) => UpdateBar(bar.High.Value, bar.Low.Value, bar.Close.Value);

    private void UpdateBar(decimal high, decimal low, decimal close)
    {
        HasInputs = true;
        _highs.Add(high);
        _lows.Add(low);
        if (!_highs.IsFull)
        {
            return;
        }

        var highestHigh = _highs.Max();
        var lowestLow = _lows.Min();
        var range = highestHigh - lowestLow;
        Value = range == 0m
            ? -50m
            : -100m * (highestHigh - close) / range;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        Value = 0m;
    }
}
