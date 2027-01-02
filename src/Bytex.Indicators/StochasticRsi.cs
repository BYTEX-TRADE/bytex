using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>
/// Stochastic RSI: the stochastic calculation applied to Wilder RSI readings.
/// The unsmoothed value sits on a 0-100 scale. A flat RSI range reads 50.
/// </summary>
public sealed class StochasticRelativeStrengthIndex : Indicator
{
    /// <summary>The RSI period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    /// <summary>The rolling RSI range this indicator is conventionally used with.</summary>
    public const int DefaultLookback = 14;

    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _window;

    public StochasticRelativeStrengthIndex(int period = DefaultPeriod, int lookback = DefaultLookback, PriceType priceType = PriceType.Last)
        : base($"STOCHRSI({period},{lookback})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(lookback, 1);
        Period = period;
        Lookback = lookback;
        _rsi = new RelativeStrengthIndex(period, priceType);
        _window = new RollingWindow(lookback);
    }

    public int Period { get; }

    public int Lookback { get; }

    /// <summary>Value in the range 0-100. 50 while warming up or on a flat RSI range.</summary>
    public decimal Value { get; private set; } = 50m;

    public override void UpdateRaw(decimal value)
    {
        _rsi.UpdateRaw(value);
        HasInputs = true;
        if (!_rsi.IsInitialized)
        {
            return;
        }

        var window = _window.Prepare(_rsi.Value);
        decimal min = window.Min();
        decimal max = window.Max();
        Value = max == min ? 50m : (_rsi.Value - min) / (max - min) * 100m;
        bool ready = window.IsFull;
        window.Commit();
        IsInitialized = ready;
    }

    public override void Reset()
    {
        base.Reset();
        _rsi.Reset();
        _window.Clear();
        Value = 50m;
    }
}
