using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness Index (E.W. Dreiss): measures whether the market is trending (values near 0) or
/// consolidating sideways (values near 100) over a rolling window of <see cref="Period"/> bars.
/// </summary>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private readonly double _logPeriod;
    private readonly RollingWindow _trueRanges;
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private decimal _lastClose;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base(FormattableString.Invariant($"CHOP({period})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
        _logPeriod = Math.Log10(period);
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

        RollingWindow.Pending tr = _trueRanges.Prepare(trueRange);
        RollingWindow.Pending highs = _highs.Prepare(high);
        RollingWindow.Pending lows = _lows.Prepare(low);
        decimal range = highs.Max() - lows.Min();

        tr.Commit();
        highs.Commit();
        lows.Commit();
        _lastClose = close;
        HasInputs = true;
        IsInitialized = _trueRanges.IsFull;

        if (!IsInitialized)
        {
            Value = 0m;
            return;
        }

        decimal trSum = _trueRanges.Sum;
        if (range <= 0m || trSum <= 0m)
        {
            Value = 0m;
            return;
        }

        double ratio = (double)(trSum / range);
        Value = (decimal)((double)Scales.Percent * Math.Log10(ratio) / _logPeriod);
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
