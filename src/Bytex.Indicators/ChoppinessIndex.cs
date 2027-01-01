using System.Numerics;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness index: <c>100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period)</c> over the last
/// <c>period</c> bars. Low values mean price travelled one way, high values that it went back and forth.
/// </summary>
/// <remarks>
/// The first bar's true range is high - low, later ones use the previous close. Until <c>period</c> bars have been
/// seen, <see cref="Value"/> applies the formula to the bars held, still over <c>log10(period)</c>. A window with no
/// price range reads 100. The oldest true range may reach back to a close outside the window, so a gap into the
/// window can put the value above 100; it is not clamped. A true-range sum below the range, which needs a close
/// outside its own bar, reads 0.
/// </remarks>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _trueRanges;
    private readonly decimal[] _highs;
    private readonly decimal[] _lows;
    private readonly BigInteger _logPeriod;
    private decimal _lastClose;
    private int _next;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base($"CHOP({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _trueRanges = new RollingWindow(period);
        _highs = new decimal[period];
        _lows = new decimal[period];
        _logPeriod = DecimalMath.Ln(period, BigInteger.One);
    }

    public int Period => _trueRanges.Capacity;

    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        decimal trueRange = HasInputs ? Math.Max(high, _lastClose) - Math.Min(low, _lastClose) : high - low;

        // The slot at _next is empty or about to be replaced by this bar.
        decimal highest = high;
        decimal lowest = low;
        for (int i = 0; i < _trueRanges.Count; i++)
        {
            if (i != _next)
            {
                highest = Math.Max(highest, _highs[i]);
                lowest = Math.Min(lowest, _lows[i]);
            }
        }

        // Everything that can overflow happens before the first field changes.
        decimal range = highest - lowest;
        _trueRanges.Add(trueRange);
        _highs[_next] = high;
        _lows[_next] = low;
        _next = (_next + 1) % Period;
        _lastClose = close;
        HasInputs = true;
        IsInitialized = _trueRanges.IsFull;

        // Sum is rounded to decimal; the ratio is taken from the exact total.
        BigInteger sum = _trueRanges.Total.Exact;
        BigInteger width = WindowTotal.Units(range);
        Value = range <= 0m ? Scales.Percent
            : sum <= width ? 0m
            : DecimalMath.ScaledLog(sum, width, _logPeriod, 100);
    }

    public override void Reset()
    {
        base.Reset();
        _trueRanges.Clear();
        _lastClose = 0m;
        _next = 0;
        Value = 0m;
    }
}
