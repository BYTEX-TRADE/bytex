using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness index (Dreiss): 100 * log10(sum of true range over the period /
/// (highest high - lowest low over the period)) / log10(period).
/// Near 100 the market is chopping sideways; near 0 it is trending.
/// The value is not capped at 100: a gap against the previous close can push
/// the summed true range past period times the high-low range, and the
/// formula then reports above 100. When the whole window has zero range
/// (highest high equals lowest low) the value is defined as 100.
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
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
        _trueRanges = new RollingWindow(period);
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period => _period;

    /// <summary>Value once initialized; 0 in a clean trend, 100 sideways or on a zero-range window, above 100 when gaps inflate true range.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("A choppiness index is built from the high, low and close of a bar, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) => throw new NotSupportedException("A choppiness index needs bars.");

    public override void Update(TradeTick tick) => throw new NotSupportedException("A choppiness index needs bars.");

    public void Update(decimal high, decimal low, decimal close)
    {
        decimal trueRange = high - low;
        if (HasInputs)
        {
            trueRange = Math.Max(trueRange, Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose)));
        }

        _lastClose = close;
        HasInputs = true;
        _trueRanges.Add(trueRange);
        _highs.Add(high);
        _lows.Add(low);

        IsInitialized = _trueRanges.IsFull;
        if (!IsInitialized)
        {
            return;
        }

        decimal range = _highs.Max() - _lows.Min();
        if (range <= 0m || _trueRanges.Sum <= 0m)
        {
            // No movement at all is the choppiest market there is.
            Value = Scales.Percent;
            return;
        }

        double ratio = (double)(_trueRanges.Sum / range);
        // No cap at 100: gaps against the previous close can legitimately
        // push this above 100 (see the class summary).
        Value = (decimal)((double)Scales.Percent * Math.Log10(ratio) / Math.Log10(_period));
    }

    public override void Reset()
    {
        base.Reset();
        _lastClose = 0m;
        _trueRanges.Clear();
        _highs.Clear();
        _lows.Clear();
        Value = 0m;
    }
}
