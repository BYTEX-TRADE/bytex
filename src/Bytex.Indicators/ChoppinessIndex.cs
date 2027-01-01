using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// The choppiness index: how much ground the window travelled against how far it actually got.
///
/// <para>
/// Over <c>period</c> bars, <c>100 * log10(sum of true ranges / (highest high - lowest low)) / log10(period)</c>.
/// The numerator is how far price moved bar by bar; the denominator is the range those bars covered between them.
/// A market that went straight from one edge of its range to the other has travelled exactly its range and reads
/// 0; one that wandered back and forth reads towards 100. The index says nothing about direction, only about how
/// much of the movement cancelled itself out.
/// </para>
/// </summary>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>
    /// The reading of a window that did not move at all: every true range is zero and the range is zero. The ratio
    /// is undefined, but the limit is 100 rather than 0 - a market whose bars keep ending where they started has
    /// travelled a full period's worth of (zero) range without covering any ground, and the index is a share of
    /// travel to range, so it reads the top of the scale rather than the bottom.
    /// </summary>
    private const decimal FlatWindow = Scales.Percent;

    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private readonly RollingWindow _trueRanges;
    private decimal _previousClose;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base($"CHOP({period})")
    {
        // One bar is no window: log10(1) is zero, so the index would divide by nothing.
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        Period = period;
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
        _trueRanges = new RollingWindow(period);
    }

    public int Period { get; }

    /// <summary>0 to 100. A low reading is a market that is going somewhere; a high one is a market that is not.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("The choppiness index is built from the high, low and close of a bar, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) => throw new NotSupportedException("A choppiness index needs bars.");

    public override void Update(TradeTick tick) => throw new NotSupportedException("A choppiness index needs bars.");

    public void Update(decimal high, decimal low, decimal close)
    {
        // True range, the way Wilder defined it: the bar's own range, or the gap from the previous close when that
        // is further. The first bar has no predecessor, so its true range is simply its range.
        decimal trueRange = high - low;
        if (HasInputs)
        {
            trueRange = Math.Max(trueRange, Math.Max(Math.Abs(high - _previousClose), Math.Abs(low - _previousClose)));
        }

        _previousClose = close;
        _highs.Add(high);
        _lows.Add(low);
        _trueRanges.Add(trueRange);
        HasInputs = true;

        if (!_trueRanges.IsFull)
        {
            // A partial window is not the period's window: its range is narrower than the one the index describes.
            return;
        }

        decimal range = _highs.Max() - _lows.Min();
        Value = range == 0m
            ? FlatWindow
            : Scales.Percent * DecimalMath.Log10(_trueRanges.Sum / range) / DecimalMath.Log10(Period);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        _trueRanges.Clear();
        _previousClose = 0m;
        Value = 0m;
    }
}
