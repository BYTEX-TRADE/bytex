using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness Index (CHOP), measuring how choppy or trending a market is.
/// Higher values indicate more choppy price action.
/// </summary>
public sealed class ChoppinessIndex : Indicator
{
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

    public decimal Value { get; private set; }

    public override void Update(Bar bar) =>
        Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) =>
        Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        decimal trueRange = high - low;

        if (HasInputs)
        {
            trueRange = Math.Max(
                trueRange,
                Math.Max(
                    Math.Abs(high - _lastClose),
                    Math.Abs(low - _lastClose)));
        }

        _lastClose = close;
        _trueRanges.Add(trueRange);
        _highs.Add(high);
        _lows.Add(low);

        HasInputs = true;
        IsInitialized = _trueRanges.IsFull;

        if (!IsInitialized)
        {
            Value = 0m;
            return;
        }

        decimal range = _highs.Max() - _lows.Min();

        // A flat window has no measurable choppiness.
        if (range <= 0m || _trueRanges.Sum <= 0m)
        {
            Value = 0m;
            return;
        }

        decimal ratio = _trueRanges.Sum / range;

        Value = (decimal)(
            100.0 * Math.Log10((double)ratio)
            / Math.Log10(_period));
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
