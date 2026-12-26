using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Williams %R: where the latest close sits in the high–low range of the last <c>period</c> bars,
/// scaled to −100…0. A close at the highest high reads 0 and a close at the lowest low reads −100.
/// </summary>
public sealed class WilliamsPercentR : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>
    /// Reading for a flat window: the highest high equals the lowest low, so the close is neither at the top
    /// nor at the bottom and the middle of the scale is reported rather than a division by zero.
    /// </summary>
    public const decimal FlatWindowValue = -50m;

    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;

    public WilliamsPercentR(int period = DefaultPeriod)
        : base($"WILLR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period { get; }

    /// <summary>Value in the range −100 to 0, or −50 while the window is flat.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        _highs.Add(bar.High.Value);
        _lows.Add(bar.Low.Value);
        HasInputs = true;

        // The current bar is one of the window's inputs, so a new high or low today is already in the range.
        decimal highest = _highs.Max();
        decimal lowest = _lows.Min();
        decimal range = highest - lowest;
        Value = range == 0m ? FlatWindowValue : -100m * (highest - bar.Close.Value) / range;

        // A partly filled window is not Williams %R yet: its range is narrower than the one the period defines.
        IsInitialized = _highs.IsFull;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Williams %R is built from the high, low and close of a bar, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Williams %R needs bars.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Williams %R needs bars.");

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        Value = 0m;
    }
}
