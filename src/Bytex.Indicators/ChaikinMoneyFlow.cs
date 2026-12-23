using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Chaikin money flow: over the period, the volume-weighted close location in
/// each bar's range. Money flow multiplier = ((close - low) - (high - close)) /
/// (high - low); money flow volume = multiplier * volume; the value is the sum
/// of money flow volume divided by the sum of volume, so it reads -1..1:
/// +1 when every close is on its high, -1 when every close is on its low.
///
/// <para>
/// A flat bar (high == low) has no range for the close to sit in, so its
/// multiplier is 0 rather than a division by zero. A window whose total
/// volume is zero reads 0. Like the money flow index it needs bars: a quote
/// or a single value carries no volume.
/// </para>
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 20;

    private readonly RollingWindow _flowVolume;
    private readonly RollingWindow _volume;

    public ChaikinMoneyFlow(int period = DefaultPeriod)
        : base($"CMF({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _flowVolume = new RollingWindow(period);
        _volume = new RollingWindow(period);
    }

    public int Period => _volume.Capacity;

    /// <summary>Value in the range -1..1.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal close = bar.Close.Value;
        decimal range = high - low;
        decimal multiplier = range == 0m ? 0m : ((close - low) - (high - close)) / range;
        _flowVolume.Add(multiplier * bar.Volume.Value);
        _volume.Add(bar.Volume.Value);
        HasInputs = true;
        IsInitialized = _volume.IsFull;
        if (IsInitialized)
        {
            // Recompute from the active samples, as MoneyFlowIndex does:
            // subtracting expired, rounded flows can leave a residue.
            decimal flow = 0m;
            decimal volume = 0m;
            for (int i = 0; i < Period; i++)
            {
                flow += _flowVolume[i];
                volume += _volume[i];
            }

            Value = volume == 0m ? 0m : flow / volume;
        }
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("A Chaikin money flow is close location and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("A Chaikin money flow needs volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("A Chaikin money flow is built from bars, whose volume is the whole of the period's.");

    public override void Reset()
    {
        base.Reset();
        _flowVolume.Clear();
        _volume.Clear();
        Value = 0m;
    }
}
