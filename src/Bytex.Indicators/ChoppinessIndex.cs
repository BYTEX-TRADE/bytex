using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness Index (CHOP): measures whether a market is consolidating (near 100) or trending (near 0)
/// over a rolling window of <c>period</c> bars.
/// </summary>
/// <remarks>
/// Formula: <c>100 * log10(sum(trueRange, period) / (highestHigh - lowestLow)) / log10(period)</c>.
/// The first bar uses <c>high - low</c> as its true range; subsequent bars include gaps from the previous close.
/// When the rolling price range (<c>highestHigh - lowestLow</c>) or the rolling true-range sum is zero,
/// the ratio is undefined and <see cref="Value"/> is reported as <c>0</c>.
/// </remarks>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private readonly double _log10Period;
    private readonly RollingWindow _trueRanges;
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private decimal _lastClose;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base($"CHOP({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
        _log10Period = Math.Log10(period);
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

        IsInitialized = true;
        decimal range = _highs.Max() - _lows.Min();
        decimal sumTrueRange = _trueRanges.Sum;
        if (range <= 0m || sumTrueRange <= 0m)
        {
            Value = 0m;
            return;
        }

        decimal ratio = sumTrueRange / range;
        double chop = 100d * Math.Log10((double)ratio) / _log10Period;
        Value = (decimal)chop;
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
