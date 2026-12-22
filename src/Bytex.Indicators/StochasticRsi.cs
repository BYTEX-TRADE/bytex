using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Stochastic RSI: the stochastic calculation applied to Wilder RSI readings.
/// The unsmoothed value says where the current RSI sits inside its own recent
/// range, on a 0–100 scale. A flat RSI range reads 50, the midpoint, rather
/// than either extreme: the RSI has not moved, so it is neither at the top
/// nor at the bottom of its range.
/// </summary>
public sealed class StochasticRsi : Indicator
{
    /// <summary>The RSI period this indicator is conventionally used with.</summary>
    public const int DefaultRsiPeriod = 14;

    /// <summary>The rolling RSI range lookback this indicator is conventionally used with.</summary>
    public const int DefaultRangeLookback = 14;

    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _range;

    public StochasticRsi(int rsiPeriod = DefaultRsiPeriod, int rangeLookback = DefaultRangeLookback, PriceType priceType = PriceType.Last)
        : base($"STOCHRSI({rsiPeriod},{rangeLookback})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rangeLookback, 1);
        _rsi = new RelativeStrengthIndex(rsiPeriod, priceType);
        _range = new RollingWindow(rangeLookback);
        RsiPeriod = rsiPeriod;
        RangeLookback = rangeLookback;
    }

    public int RsiPeriod { get; }

    public int RangeLookback { get; }

    /// <summary>The underlying Wilder RSI reading, once it is initialized.</summary>
    public decimal RsiValue => _rsi.Value;

    /// <summary>Unsmoothed stochastic RSI value in the range 0–100.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        HasInputs = true;
        _rsi.UpdateRaw(value);

        // Only initialized RSI readings enter the range: a still-seeding RSI
        // would pin the window to values the textbook definition never reports.
        if (!_rsi.IsInitialized)
        {
            return;
        }

        _range.Add(_rsi.Value);
        decimal lowest = _range.Min();
        decimal highest = _range.Max();
        decimal span = highest - lowest;
        Value = span == 0m ? Scales.Percent / 2m : (_rsi.Value - lowest) / span * Scales.Percent;
        IsInitialized = _range.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _range.Clear();
        Value = 0m;
    }
}
