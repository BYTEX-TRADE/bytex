using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Chaikin money flow: the volume-weighted average of where each bar closed
/// inside its own range, over a rolling window of bars.
///
/// <para>
/// Each bar contributes signed volume
/// <c>volume × (2 × close − high − low) / (high − low)</c>: a close on the
/// high contributes its whole volume positively, a close on the low the same
/// amount negatively, and a close in the middle nothing. The value is the
/// sum of signed volume over the window divided by the sum of volume, so it
/// always lies in −1..1. A zero-range bar (high == low) has no closing
/// location to measure and contributes zero signed volume; its volume still
/// counts in the denominator, because the volume traded even though it says
/// nothing about pressure. A window whose total volume is zero reads 0 once
/// full: no volume arrived, so there is no pressure either way, and 0 is the
/// middle of the scale rather than a missing value.
/// </para>
///
/// <para>
/// <see cref="Indicator.IsInitialized"/> becomes true only when the window
/// holds <see cref="Period"/> bars, so the first textbook value is on bar
/// <see cref="Period"/>. Before that <see cref="Value"/> stays 0.
/// </para>
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 20;

    private readonly RollingWindow _signedVolume;
    private readonly RollingWindow _volume;

    public ChaikinMoneyFlow(int period = DefaultPeriod)
        : base($"CMF({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _signedVolume = new RollingWindow(period);
        _volume = new RollingWindow(period);
    }

    public int Period => _signedVolume.Capacity;

    /// <summary>Value in the range −1..1; 0 until the window fills, and 0 for a full zero-volume window.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal close = bar.Close.Value;
        decimal volume = bar.Volume.Value;
        decimal range = high - low;

        // A zero-range bar contributes zero signed volume (see class remarks);
        // guarding here also keeps a degenerate bar from dividing by zero.
        decimal signed = range == 0m ? 0m : volume * (2m * close - high - low) / range;

        _signedVolume.Add(signed);
        _volume.Add(volume);
        HasInputs = true;

        if (!_signedVolume.IsFull)
        {
            return;
        }

        // Recompute from the active samples instead of trusting a running
        // total: subtracting expired, rounded contributions can otherwise
        // leave a residual signed volume in a window that no longer holds it.
        decimal signedTotal = 0m;
        decimal volumeTotal = 0m;
        for (int i = 0; i < Period; i++)
        {
            signedTotal += _signedVolume[i];
            volumeTotal += _volume[i];
        }

        Value = volumeTotal == 0m ? 0m : signedTotal / volumeTotal;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("A Chaikin money flow is closing location and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("A Chaikin money flow needs volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("A Chaikin money flow is built from bars, whose volume is the whole of the period's.");

    public override void Reset()
    {
        base.Reset();
        _signedVolume.Clear();
        _volume.Clear();
        Value = 0m;
    }
}
