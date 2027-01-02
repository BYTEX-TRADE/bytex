using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Stochastic RSI (STOCHRSI): the stochastic oscillator applied to RSI values
/// instead of price. Raw %K places the current RSI inside its own recent
/// range; %K and %D are simple-moving-average smoothings of that raw value.
/// </summary>
/// <remarks>
/// A flat RSI window (highest equals lowest) reads as the neutral midpoint,
/// matching <see cref="Stochastics"/>. The indicator reports
/// <see cref="Indicator.IsInitialized"/> only once the RSI, the stochastic
/// window and both smoothings have all filled, so the first reported value
/// is the textbook one rather than a still-settling estimate.
/// </remarks>
public sealed class StochasticRsi : Indicator
{
    /// <summary>The RSI period this indicator is conventionally used with.</summary>
    public const int DefaultRsiPeriod = 14;

    /// <summary>The stochastic window this indicator is conventionally used with.</summary>
    public const int DefaultStochasticPeriod = 14;

    /// <summary>The %K smoothing this indicator is conventionally used with.</summary>
    public const int DefaultKPeriod = 3;

    /// <summary>The %D smoothing this indicator is conventionally used with.</summary>
    public const int DefaultDPeriod = 3;

    private const decimal NeutralValue = 50m;

    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _rsiWindow;
    private readonly SimpleMovingAverage _k;
    private readonly SimpleMovingAverage _d;

    public StochasticRsi(
        int rsiPeriod = DefaultRsiPeriod,
        int stochasticPeriod = DefaultStochasticPeriod,
        int kPeriod = DefaultKPeriod,
        int dPeriod = DefaultDPeriod,
        PriceType priceType = PriceType.Last)
        : base($"STOCHRSI({rsiPeriod},{stochasticPeriod},{kPeriod},{dPeriod})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(stochasticPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(kPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(dPeriod, 1);
        RsiPeriod = rsiPeriod;
        StochasticPeriod = stochasticPeriod;
        KPeriod = kPeriod;
        DPeriod = dPeriod;
        _rsi = new RelativeStrengthIndex(rsiPeriod, priceType);
        _rsiWindow = new RollingWindow(stochasticPeriod);
        _k = new SimpleMovingAverage(kPeriod);
        _d = new SimpleMovingAverage(dPeriod);
    }

    public int RsiPeriod { get; }

    public int StochasticPeriod { get; }

    public int KPeriod { get; }

    public int DPeriod { get; }

    /// <summary>The underlying RSI value, in the range 0–100.</summary>
    public decimal RsiValue => _rsi.Value;

    /// <summary>Smoothed %K, in the range 0–100.</summary>
    public decimal ValueK { get; private set; }

    /// <summary>%D, the smoothing of %K, in the range 0–100.</summary>
    public decimal ValueD { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _rsi.UpdateRaw(value);
        HasInputs = true;
        if (!_rsi.IsInitialized)
        {
            return;
        }

        var window = _rsiWindow.Prepare(_rsi.Value);
        decimal highest = window.Max();
        decimal lowest = window.Min();
        decimal range = highest - lowest;
        decimal rawK = range == 0m ? NeutralValue : (_rsi.Value - lowest) / range * Scales.Percent;
        window.Commit();

        if (!_rsiWindow.IsFull)
        {
            return;
        }

        _k.UpdateRaw(rawK);
        if (!_k.IsInitialized)
        {
            return;
        }

        ValueK = _k.Value;
        _d.UpdateRaw(ValueK);
        if (_d.IsInitialized)
        {
            ValueD = _d.Value;
            IsInitialized = true;
        }
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _rsiWindow.Clear();
        _k.Reset();
        _d.Reset();
        ValueK = 0m;
        ValueD = 0m;
    }
}
