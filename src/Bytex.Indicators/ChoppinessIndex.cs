using System.Numerics;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Measures the true-range path relative to the high-low span over the last N bars.
/// A gap from before the window contributes to the path and can put CHOP above 100.
/// </summary>
public sealed class ChoppinessIndex : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly (decimal High, decimal Low, BigInteger TrueRange)[] _window;
    private readonly double _logPeriod;
    private BigInteger _path;
    private decimal _lastClose;
    private int _next;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base(FormattableString.Invariant($"CHOP({period})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _window = new (decimal, decimal, BigInteger)[period];
        _logPeriod = Math.Log10(period);
    }

    public int Period => _window.Length;

    /// <summary>Zero during warm-up and whenever all highs and lows in the window coincide.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(high, low);

        // Store each range when the previous close is known, even for the bar that
        // will later become the oldest in the window. Fixed units keep large gaps
        // from rounding away small ranges that must survive the gap's eviction.
        decimal top = HasInputs ? Math.Max(high, _lastClose) : high;
        decimal bottom = HasInputs ? Math.Min(low, _lastClose) : low;
        BigInteger range = WindowTotal.Units(top) - WindowTotal.Units(bottom);
        _path += range - _window[_next].TrueRange;
        _window[_next] = (high, low, range);
        _lastClose = close;
        HasInputs = true;
        if (++_next == Period)
        {
            _next = 0;
            IsInitialized = true;
        }

        if (!IsInitialized)
        {
            return;
        }

        foreach (var bar in _window)
        {
            high = Math.Max(high, bar.High);
            low = Math.Min(low, bar.Low);
        }

        BigInteger span = WindowTotal.Units(high) - WindowTotal.Units(low);
        if (span.IsZero)
        {
            Value = 0m;
            return;
        }

        // Divide in fixed point before taking the logarithm. The ratio is at least
        // one, so 64 fractional bits cover the precision of the log input.
        const int fractionBits = 64;
        BigInteger ratio = (_path << fractionBits) / span;
        Value = (decimal)(100 * Math.Log10(Math.ScaleB((double)ratio, -fractionBits)) / _logPeriod);
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_window);
        _path = BigInteger.Zero;
        _lastClose = 0m;
        _next = 0;
        Value = 0m;
    }
}
