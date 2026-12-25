using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Stochastic RSI (Chande &amp; Kroll): the stochastic oscillator applied to RSI
/// instead of price. %K is where the current RSI sits inside its own range
/// over the last <c>stochPeriod</c> RSI values; %D is a simple moving average
/// of %K. It reaches its extremes far more often than RSI itself, which is
/// the point: it measures momentum relative to recent momentum.
/// </summary>
/// <remarks>
/// Warm-up follows the textbook definition, as elsewhere in this library:
/// %K needs <c>stochPeriod</c> initialised RSI values and %D needs
/// <c>dPeriod</c> %K values, so <see cref="Indicator.IsInitialized"/> first
/// turns true after <c>rsiPeriod + stochPeriod + dPeriod - 1</c> prices.
/// RSI values from before the RSI itself is initialised are never admitted
/// to the window. A flat RSI window (highest == lowest, e.g. a one-way
/// market pinning RSI at 100) reports the 50 midpoint rather than dividing
/// by zero, matching <see cref="Stochastics"/>.
/// </remarks>
public sealed class StochasticRsi : Indicator
{
    /// <summary>The RSI period this indicator is conventionally used with.</summary>
    public const int DefaultRsiPeriod = 14;

    /// <summary>The stochastic lookback this indicator is conventionally used with.</summary>
    public const int DefaultStochPeriod = 14;

    /// <summary>The %D smoothing period this indicator is conventionally used with.</summary>
    public const int DefaultDPeriod = 3;

    /// <summary>%K when the RSI window is flat: RSI is neither at its high nor its low, so it reads as the middle.</summary>
    private const decimal NeutralValue = 50m;

    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _rsiWindow;
    private readonly SimpleMovingAverage _d;

    public StochasticRsi(
        int rsiPeriod = DefaultRsiPeriod,
        int stochPeriod = DefaultStochPeriod,
        int dPeriod = DefaultDPeriod,
        PriceType priceType = PriceType.Last)
        : base($"STOCHRSI({rsiPeriod},{stochPeriod},{dPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(stochPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(dPeriod, 1);
        RsiPeriod = rsiPeriod;
        StochPeriod = stochPeriod;
        DPeriod = dPeriod;
        _rsi = new RelativeStrengthIndex(rsiPeriod, priceType);
        _rsiWindow = new RollingWindow(stochPeriod);
        _d = new SimpleMovingAverage(dPeriod);
    }

    public int RsiPeriod { get; }

    public int StochPeriod { get; }

    public int DPeriod { get; }

    /// <summary>The underlying RSI value, exposed so a strategy need not run a second RSI beside this one.</summary>
    public decimal Rsi => _rsi.Value;

    /// <summary>%K in the range 0–100.</summary>
    public decimal ValueK { get; private set; }

    /// <summary>%D in the range 0–100: the SMA of %K over <see cref="DPeriod"/>.</summary>
    public decimal ValueD { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _rsi.UpdateRaw(value);
        HasInputs = true;
        if (!_rsi.IsInitialized)
        {
            return;
        }

        _rsiWindow.Add(_rsi.Value);
        if (!_rsiWindow.IsFull)
        {
            return;
        }

        decimal highest = _rsiWindow.Max();
        decimal lowest = _rsiWindow.Min();
        decimal range = highest - lowest;
        ValueK = range == 0m ? NeutralValue : (_rsi.Value - lowest) / range * Scales.Percent;
        _d.UpdateRaw(ValueK);
        ValueD = _d.Value;
        IsInitialized = _d.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _rsiWindow.Clear();
        _d.Reset();
        ValueK = 0m;
        ValueD = 0m;
    }
}
