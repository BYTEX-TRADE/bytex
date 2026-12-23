using Bytex.Core;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R: where the close sits inside the recent high-low range, on a
/// -100 to 0 scale. 0 means the close is at the highest high of the window,
/// -100 means it is at the lowest low. A flat window reads -50.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;

    public WilliamsPercentR(int period = 14)
        : base(period)
    {
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    protected override void OnBar(Bar bar)
    {
        _highs.Add(bar.High);
        _lows.Add(bar.Low);
        if (!_highs.IsFull)
        {
            return;
        }

        var highestHigh = _highs.Max();
        var lowestLow = _lows.Min();
        var range = highestHigh - lowestLow;
        Value = range == 0m
            ? -50m
            : -100m * (highestHigh - bar.Close) / range;
        IsReady = true;
    }

    protected override void OnReset()
    {
        _highs.Reset();
        _lows.Reset();
    }
}
