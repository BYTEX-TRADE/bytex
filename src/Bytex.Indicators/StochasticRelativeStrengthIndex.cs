using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Stochastic RSI: where the latest Wilder RSI sits within the range of the last
/// <see cref="StochasticPeriod"/> initialized RSI readings, on a 0–100 scale and unsmoothed.
/// </summary>
/// <remarks>
/// <para>
/// <c>Value = 100 * (rsi - lowest) / (highest - lowest)</c> over the window, which includes the current reading.
/// When every reading in the window is the same - including the constant series and the steady climb, whose RSI
/// stays at 100 - the range is flat and the value is 50, the midpoint, rather than a division by zero.
/// </para>
/// <para>
/// Only initialized RSI readings enter the window, so the first value appears on the
/// <c>rsiPeriod + stochasticPeriod</c>-th input: <c>rsiPeriod + 1</c> prices to warm the RSI up, then
/// <c>stochasticPeriod - 1</c> more readings to fill the window. A <see cref="StochasticPeriod"/> of 1 compares
/// each reading only with itself and so always reads 50.
/// </para>
/// </remarks>
public sealed class StochasticRelativeStrengthIndex : Indicator
{
    /// <summary>The RSI period this indicator is conventionally used with.</summary>
    public const int DefaultRsiPeriod = 14;

    /// <summary>The range lookback this indicator is conventionally used with.</summary>
    public const int DefaultStochasticPeriod = 14;

    private const decimal FlatRange = 50m;

    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _readings;

    public StochasticRelativeStrengthIndex(
        int rsiPeriod = DefaultRsiPeriod,
        int stochasticPeriod = DefaultStochasticPeriod,
        PriceType priceType = PriceType.Last)
        : base($"STOCHRSI({rsiPeriod},{stochasticPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(stochasticPeriod, 1);
        _rsi = new RelativeStrengthIndex(rsiPeriod, priceType);
        _readings = new RollingWindow(stochasticPeriod);
    }

    /// <summary>The Wilder RSI period.</summary>
    public int RsiPeriod => _rsi.Period;

    /// <summary>How many initialized RSI readings the high-low range covers, the current one included.</summary>
    public int StochasticPeriod => _readings.Capacity;

    /// <summary>Value in the range 0–100; 50 while the window's readings are all equal.</summary>
    public decimal Value { get; private set; }

    /// <summary>The Wilder RSI reading the current value is computed from.</summary>
    public decimal Rsi { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        HasInputs = true;
        _rsi.UpdateRaw(value);
        if (!_rsi.IsInitialized)
        {
            return;
        }

        Rsi = _rsi.Value;
        _readings.Add(Rsi);
        if (!_readings.IsFull)
        {
            return;
        }

        decimal highest = _readings.Max();
        decimal lowest = _readings.Min();
        decimal range = highest - lowest;
        Value = range == 0m ? FlatRange : (Rsi - lowest) * Scales.Percent / range;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _readings.Clear();
        Value = 0m;
        Rsi = 0m;
    }
}
