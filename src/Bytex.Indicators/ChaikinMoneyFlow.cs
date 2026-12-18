using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Chaikin money flow: where closes sit inside their bars' ranges, weighted by
/// volume, over a rolling window.
///
/// For each bar the money-flow multiplier is
/// ((close - low) - (high - close)) / (high - low), in [-1, 1]: +1 when the
/// close is on the high, -1 when it is on the low, 0 mid-range or on a flat
/// bar (high == low carries no location information, so it contributes zero
/// rather than dividing by zero). The indicator is the sum of
/// multiplier x volume over the window divided by the sum of volume, so it
/// also lies in [-1, 1] and reads as the volume-weighted average close
/// location. It complements OBV (cumulative, unbounded, sign-of-close-change)
/// and MFI (typical-price based): CMF asks whether volume is arriving on bars
/// that close strong or bars that close weak.
///
/// It needs a bar's high, low, close and volume. A single value, a quote or a
/// trade carries none of that, so those updates are refused rather than
/// measured as something they are not. A window whose total volume is zero
/// has nothing to weight: <see cref="Indicator.IsInitialized"/> stays false
/// instead of reporting a neutral-looking zero.
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 20;

    private readonly RollingWindow _moneyFlowVolume;
    private readonly RollingWindow _volume;

    public ChaikinMoneyFlow(int period = DefaultPeriod)
        : base($"CMF({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _moneyFlowVolume = new RollingWindow(period);
        _volume = new RollingWindow(period);
    }

    public int Period { get; }

    /// <summary>Value in the range -1 to 1 once initialized; 0 before that.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar) =>
        Update(bar.High.Value, bar.Low.Value, bar.Close.Value, bar.Volume.Value);

    public void Update(decimal high, decimal low, decimal close, decimal volume)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(high, low);
        ArgumentOutOfRangeException.ThrowIfLessThan(volume, 0m);

        decimal range = high - low;
        decimal multiplier = range == 0m
            ? 0m
            : ((close - low) - (high - close)) / range;

        _moneyFlowVolume.Add(multiplier * volume);
        _volume.Add(volume);
        HasInputs = true;

        if (_volume.IsFull && _volume.Sum > 0m)
        {
            Value = _moneyFlowVolume.Sum / _volume.Sum;
            IsInitialized = true;
        }
        else
        {
            // Not enough bars yet, or a full window with no volume to weight:
            // either way there is no measurement to report.
            Value = 0m;
            IsInitialized = false;
        }
    }

    public override void UpdateRaw(decimal value) =>
        throw new InvalidOperationException(
            "ChaikinMoneyFlow needs a bar's high, low, close and volume; a single value cannot be measured.");

    public override void Reset()
    {
        base.Reset();
        _moneyFlowVolume.Clear();
        _volume.Clear();
        Value = 0m;
    }
}
