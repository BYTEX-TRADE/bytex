using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Chaikin money flow: where each bar closes inside its own range, weighted by
/// the volume traded there, summed over the period. Reads -1 (every close on
/// the low) to +1 (every close on the high); zero is no net pressure either way.
///
/// <para>
/// It needs the full bar - high, low, close and volume - so a quote, a trade or
/// a single value is refused rather than measured as if the missing parts were
/// known. A bar with no range (high == low) contributes no money flow, but its
/// volume still counts in the denominator: volume traded at one price is real
/// volume that showed no directional pressure.
/// </para>
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
    public const int DefaultPeriod = 20;

    private readonly RollingWindow _moneyFlowVolume;
    private readonly RollingWindow _volume;

    public ChaikinMoneyFlow(int period = DefaultPeriod)
        : base($"CMF({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _moneyFlowVolume = new RollingWindow(period);
        _volume = new RollingWindow(period);
    }

    public int Period => _volume.Capacity;

    /// <summary>Value from -1 to 1 once <see cref="Indicator.IsInitialized"/>.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) =>
        Update(bar.High.Value, bar.Low.Value, bar.Close.Value, bar.Volume.Value);

    public void Update(decimal high, decimal low, decimal close, decimal volume)
    {
        decimal range = high - low;
        decimal multiplier = range == 0m ? 0m : ((close - low) - (high - close)) / range;
        _moneyFlowVolume.Add(multiplier * volume);
        _volume.Add(volume);
        HasInputs = true;

        if (!_volume.IsFull)
        {
            return;
        }

        // No volume at all in the window is no pressure measured, not pressure
        // of either sign, so the value is zero rather than a division by zero.
        Value = _volume.Sum == 0m ? 0m : _moneyFlowVolume.Sum / _volume.Sum;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Chaikin money flow needs a bar's range and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Chaikin money flow needs volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Chaikin money flow is built from bars, whose range and volume are the whole of the period's.");

    public override void Reset()
    {
        base.Reset();
        _moneyFlowVolume.Clear();
        _volume.Clear();
        Value = 0m;
    }
}
