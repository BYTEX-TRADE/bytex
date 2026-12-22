using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Chaikin Money Flow (CMF): volume-weighted closing pressure over a rolling bar window,
/// bounded in [-1, 1].
///
/// <para>
/// Each bar multiplies its traded volume by the close-location multiplier
/// <c>(2 * Close - High - Low) / (High - Low)</c>. Summing signed volumes over the
/// rolling window and dividing by total window volume measures net accumulation (+1)
/// versus distribution (-1). A zero-range bar (<c>High == Low</c>) contributes zero
/// signed volume, and a zero-volume window evaluates to <c>0</c>.
/// </para>
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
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

    public int Period => _volume.Capacity;

    /// <summary>Volume-weighted money flow oscillator in [-1, 1]; 0 when window volume is zero.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal range = bar.High.Value - bar.Low.Value;
        decimal volume = bar.Volume.Value;
        decimal signedVolume = 0m;

        if (range != 0m && volume != 0m)
        {
            decimal numerator = 2m * bar.Close.Value - bar.High.Value - bar.Low.Value;
            try
            {
                signedVolume = (numerator * volume) / range;
            }
            catch (OverflowException)
            {
                signedVolume = (numerator / range) * volume;
            }
        }

        _signedVolume.Add(signedVolume);
        _volume.Add(volume);
        HasInputs = true;

        if (!_volume.IsFull)
        {
            return;
        }

        // Recompute directly over the active window so expired rounded bars cannot
        // leave cumulative subtraction residuals.
        decimal totalSignedVolume = 0m;
        decimal totalVolume = 0m;
        for (int i = 0; i < Period; i++)
        {
            totalSignedVolume += _signedVolume[i];
            totalVolume += _volume[i];
        }

        Value = totalVolume == 0m ? 0m : totalSignedVolume / totalVolume;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Chaikin money flow requires high, low, close and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Chaikin money flow requires bar range and volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Chaikin money flow is defined over bars with high-low range and period volume.");

    public override void Reset()
    {
        base.Reset();
        _signedVolume.Clear();
        _volume.Clear();
        Value = 0m;
    }
}
