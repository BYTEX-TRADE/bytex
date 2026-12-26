using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness Index (CHOP): measures whether the market is trending or consolidating on a 0–100 scale.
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
        : base($"CHOP({period})")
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

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("ChoppinessIndex requires the high, low and close of a bar, so a single value cannot feed it.");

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

        if (_trueRanges.IsFull)
        {
            IsInitialized = true;
            decimal range = _highs.Max() - _lows.Min();
            decimal sumTr = _trueRanges.Sum;
            if (range <= 0m || sumTr <= 0m)
            {
                Value = 0m;
            }
            else
            {
                double ratio = (double)(sumTr / range);
                Value = (decimal)(100.0 * Math.Log10(ratio) / _logPeriod);
            }
        }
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
