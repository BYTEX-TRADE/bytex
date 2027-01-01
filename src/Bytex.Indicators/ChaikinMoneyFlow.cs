using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Chaikin money flow: volume-weighted closing pressure over a rolling window, from -1 to 1.
///
/// <para>
/// Each bar contributes its volume signed by where the close sat inside the bar's range:
/// <c>((close - low) - (high - close)) / (high - low)</c>, which is 1 for a close on the high, -1 for a
/// close on the low and 0 at the midpoint. The index is the sum of those signed volumes over the period
/// divided by the period's total volume, so a bar that traded heavily counts for more than a quiet one.
/// </para>
///
/// <para>
/// Two conventions for bars that carry no signal. A zero-range bar (high equals low) has no closing
/// position to read, so it contributes zero signed volume while its volume still counts in the total:
/// it dilutes the reading rather than vanishing from it. A window whose total volume is zero has
/// nothing to weigh, so the value is 0 once the window is full - the same reading a perfectly balanced
/// window gives, which is the honest answer for a market that did not trade.
/// </para>
///
/// <para>
/// It needs a bar's range and volume, so a single value, a quote or a trade is refused rather than
/// measured as something it is not.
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

    public int Period => _signedVolume.Capacity;

    /// <summary>Value from -1 to 1.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal range = high - low;
        decimal multiplier = range == 0m ? 0m : ((bar.Close.Value - low) - (high - bar.Close.Value)) / range;

        _signedVolume.Add(multiplier * bar.Volume.Value);
        _volume.Add(bar.Volume.Value);
        HasInputs = true;

        if (!_signedVolume.IsFull)
        {
            return;
        }

        Value = _volume.Sum == 0m ? 0m : _signedVolume.Sum / _volume.Sum;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("A Chaikin money flow is range and volume, so a single value cannot feed it.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("A Chaikin money flow needs a bar's range and volume, which a quote does not carry.");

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
