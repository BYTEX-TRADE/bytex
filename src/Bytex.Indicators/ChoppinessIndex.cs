using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness Index: <c>100 × log10(sum(trueRange) / (highestHigh − lowestLow)) / log10(period)</c> over the last
/// <c>period</c> bars. Values near 100 mean price is moving sideways; values near 0 mean it is trending.
/// </summary>
/// <remarks>
/// The true range of the first input is <c>high − low</c>; afterwards it also uses the previous close. The
/// indicator is initialised once <c>period</c> bars have been seen. When the whole window has no price range
/// (highest high equals lowest low) the ratio is undefined, and the value is reported as 0 instead of raising.
/// </remarks>
public sealed class ChoppinessIndex : Indicator
{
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

    public override void UpdateRaw(decimal value) => Update(value, value, value);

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

        if (!_trueRanges.IsFull)
        {
            return;
        }

        decimal range = _highs.Max() - _lows.Min();
        if (range <= 0m)
        {
            Value = 0m;
        }
        else
        {
            // The sum of true ranges can never be below the window's own range, so the ratio is at least 1 and at
            // most the period; the clamp only absorbs the last digit of floating-point rounding.
            double ratio = (double)(_trueRanges.Sum / range);
            double chop = 100d * Math.Log10(ratio) / _logPeriod;
            Value = (decimal)Math.Clamp(chop, 0d, 100d);
        }

        IsInitialized = true;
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
