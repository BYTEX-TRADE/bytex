using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Stochastic RSI: the stochastic calculation applied to Wilder RSI readings, unsmoothed, on a 0-100 scale.
/// </summary>
/// <remarks>
/// <para>
/// Only initialized RSI readings enter the rolling range, so the first value arrives on input
/// <c>rsiPeriod + stochPeriod</c>: the RSI needs <c>rsiPeriod + 1</c> prices, and the range needs
/// <c>stochPeriod</c> readings of it. Until then <see cref="Value"/> is 0 and <c>IsInitialized</c> is false.
/// </para>
/// <para>
/// When every RSI reading in the range is equal, the range is flat and the value is 50, the same convention
/// <see cref="Stochastics"/> uses for a flat window. A flat price series leaves the RSI at 100, so it reads 50 here.
/// </para>
/// </remarks>
public sealed class StochasticRsi : Indicator
{
    /// <summary>The RSI period this indicator is conventionally used with.</summary>
    public const int DefaultRsiPeriod = 14;

    /// <summary>The rolling-range lookback this indicator is conventionally used with.</summary>
    public const int DefaultStochPeriod = 14;

    /// <summary>The value reported when the RSI range is flat: the reading is neither at its high nor at its low.</summary>
    private const decimal NeutralValue = 50m;

    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _readings;

    public StochasticRsi(int rsiPeriod = DefaultRsiPeriod, int stochPeriod = DefaultStochPeriod, PriceType priceType = PriceType.Last)
        : base($"STOCHRSI({rsiPeriod},{stochPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(stochPeriod, 1);
        _rsi = new RelativeStrengthIndex(rsiPeriod, priceType);
        _readings = new RollingWindow(stochPeriod);
        RsiPeriod = rsiPeriod;
        StochPeriod = stochPeriod;
    }

    public int RsiPeriod { get; }

    public int StochPeriod { get; }

    /// <summary>Value in the range 0-100.</summary>
    public decimal Value { get; private set; }

    /// <summary>The Wilder RSI reading the latest value was measured from.</summary>
    public decimal Rsi { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _rsi.UpdateRaw(value);
        HasInputs = true;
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

        decimal lowest = _readings.Min();
        decimal range = _readings.Max() - lowest;
        Value = range == 0m ? NeutralValue : (Rsi - lowest) / range * Scales.Percent;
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
