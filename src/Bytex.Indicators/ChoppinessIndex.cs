using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness Index: <c>100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period)</c>.
/// Low values mean price moved mostly one way over the window, high values mean it moved back and forth.
/// </summary>
/// <remarks>
/// The value can exceed 100, because the first true range in a window can include a gap from the bar before
/// the window. A window with no price range at all reads 100.
/// </remarks>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _trueRanges;
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private decimal _lastClose;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base($"CHOP({period})")
    {
        // log10(1) is zero, so one bar has no defined value.
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        Period = period;
        _trueRanges = new RollingWindow(period);
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public int Period { get; }

    /// <summary>Zero until <see cref="Indicator.IsInitialized"/>.</summary>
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

        // The sum of true ranges is the one step here that can overflow, so it goes first.
        _trueRanges.Add(trueRange);
        _highs.Add(high);
        _lows.Add(low);
        _lastClose = close;
        HasInputs = true;

        if (!_trueRanges.IsFull)
        {
            return;
        }

        decimal range = _highs.Max() - _lows.Min();
        if (range == 0m)
        {
            Value = Scales.Percent;
        }
        else
        {
            // Only the unitless ratio leaves decimal arithmetic, for the logarithm.
            double ratio = (double)(_trueRanges.Sum / range);
            Value = (decimal)(Math.Log10(ratio) / Math.Log10(Period)) * Scales.Percent;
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
