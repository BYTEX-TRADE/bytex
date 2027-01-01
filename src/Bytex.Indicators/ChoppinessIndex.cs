using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Choppiness Index (CHOP): <c>100 * log10(sum(TR) / (highestHigh - lowestLow)) / log10(period)</c>
/// over the last <c>period</c> bars. Values near 100 mean a sideways, choppy market; values near 0
/// mean a directional move. The true range of a bar uses the previous close; the very first bar of
/// the series uses its high-low range.
/// </summary>
/// <remarks>
/// Warm-up: the index needs <c>period</c> bars, and <see langword="true"/> once initialized turns true on bar
/// <c>period</c>. Before that it reports the value over the bars seen so far once at least two bars
/// are available, and 0 before that.
/// A window whose highest high equals its lowest low (every price identical, so the sum of true
/// ranges is also zero) has no defined ratio; it reports <see cref="FlatWindowValue"/> (50).
/// The result is clamped to [0, 100]: a gap before the window can make a true range larger than the
/// window's own high-low range, which would otherwise push the ratio above <c>period</c>.
/// The logarithm is evaluated in <see cref="double"/>; the index is a dimensionless oscillator, not
/// a price, quantity or balance.
/// </remarks>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>The value reported when the window's high-low range is zero.</summary>
    public const decimal FlatWindowValue = 50m;

    private readonly int _period;
    private readonly Queue<(decimal High, decimal Low, decimal TrueRange)> _window = new();
    private decimal _lastClose;
    private int _count;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base($"CHOP({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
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
        _count++;

        _window.Enqueue((high, low, trueRange));
        if (_window.Count > _period)
        {
            _window.Dequeue();
        }

        if (_window.Count >= 2)
        {
            Value = Compute();
        }

        IsInitialized = _count >= _period;
    }

    private decimal Compute()
    {
        decimal sumTrueRange = 0m;
        decimal highest = decimal.MinValue;
        decimal lowest = decimal.MaxValue;
        foreach ((decimal high, decimal low, decimal trueRange) in _window)
        {
            sumTrueRange += trueRange;
            highest = Math.Max(highest, high);
            lowest = Math.Min(lowest, low);
        }

        decimal range = highest - lowest;
        if (range == 0m || sumTrueRange <= 0m)
        {
            return FlatWindowValue;
        }

        double ratio = (double)(sumTrueRange / range);
        double chop = 100d * Math.Log10(ratio) / Math.Log10(_window.Count);
        if (double.IsNaN(chop) || double.IsInfinity(chop))
        {
            return FlatWindowValue;
        }

        decimal result = (decimal)chop;
        return Math.Clamp(result, 0m, 100m);
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        _lastClose = 0m;
        _count = 0;
        Value = 0m;
    }
}
