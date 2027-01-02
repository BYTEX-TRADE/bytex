using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness Index (E. W. Dreiss): how much of the recent price travel was
/// sideways churn rather than directional progress.
///
/// CHOP(n) = 100 * log10( sum of the last n true ranges / (highest high - lowest low over n bars) ) / log10(n)
///
/// A market that travels in a straight line spends one true range per bar to
/// cover the whole window range, so the ratio is 1 and the index is 0. A
/// market that churns inside a narrow range spends many true ranges to cover
/// almost no ground, the ratio approaches n and the index approaches 100.
/// Values above roughly 61.8 are conventionally read as choppy/range-bound,
/// below roughly 38.2 as trending; those thresholds are the author's, not
/// part of the definition, so they are not baked in here.
///
/// Edge cases, decided rather than left to arithmetic accidents:
/// - A perfectly flat window (highest high equals lowest low, which also
///   forces every true range to zero) reports 100: no directional progress
///   at all is the most choppy a market can be. The textbook formula is
///   0/0 there.
/// - The result is clamped to [0, 100]. A gap into the first window can
///   otherwise push the ratio past n, because the first true range is
///   measured against a close from before the window.
/// - Before the window fills, <see cref="Value"/> is the same formula over
///   the bars seen so far (with their count as n), and
///   <see cref="Indicator.IsInitialized"/> stays false until the full
///   period has been seen. A single bar reports 0, because log10(1) is 0
///   and the index is undefined for n = 1, which is also why a period
///   below 2 is refused.
/// - Raw values are treated as bars with high = low = close, matching
///   <see cref="AverageTrueRange.UpdateRaw"/>: the true range of a raw
///   input is its absolute change from the previous input.
/// </summary>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private readonly RollingWindow _trueRanges;
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private decimal _lastClose;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base($"CHOP({period})")
    {
        // log10(1) is zero, so the index is undefined for a period of one.
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
        _trueRanges = new RollingWindow(period);
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period => _period;

    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        decimal trueRange = high - low;
        if (HasInputs)
        {
            trueRange = Math.Max(trueRange, Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose)));
        }

        var ranges = _trueRanges.Prepare(trueRange);
        var highs = _highs.Prepare(high);
        var lows = _lows.Prepare(low);

        ranges.Commit();
        highs.Commit();
        lows.Commit();

        int count = _trueRanges.Count;
        decimal range = _highs.Max() - _lows.Min();
        decimal value;
        if (count < 2)
        {
            value = 0m;
        }
        else if (range == 0m)
        {
            value = 100m;
        }
        else
        {
            double ratio = (double)(_trueRanges.Sum / range);
            double chop = 100d * Math.Log10(ratio) / Math.Log10(count);
            value = (decimal)Math.Clamp(chop, 0d, 100d);
        }
        _lastClose = close;
        Value = value;
        HasInputs = true;
        IsInitialized = _trueRanges.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _trueRanges.Clear();
        _highs.Clear();
        _lows.Clear();
        _lastClose = 0m;
        Value = 0m;
    }
}
