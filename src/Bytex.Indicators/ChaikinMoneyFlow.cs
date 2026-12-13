using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Chaikin Money Flow (CMF): volume-weighted accumulation/distribution over a rolling window, bounded in [-1, 1].
///
/// <para>
/// Like <see cref="MoneyFlowIndex"/>, CMF requires bar volume and high/low range, so single-price, quote, and trade
/// updates are refused rather than producing a meaningless constant.
/// </para>
/// </summary>
public sealed class ChaikinMoneyFlow : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 20;

    private readonly RollingWindow _moneyFlowVolumes;
    private readonly RollingWindow _volumes;

    public ChaikinMoneyFlow(int period = DefaultPeriod)
        : base($"CMF({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _moneyFlowVolumes = new RollingWindow(period);
        _volumes = new RollingWindow(period);
    }

    public int Period => _volumes.Capacity;

    /// <summary>Value in the range -1 to 1.</summary>
    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal range = bar.High.Value - bar.Low.Value;
        decimal multiplier = range == 0m
            ? 0m
            : ((bar.Close.Value - bar.Low.Value) - (bar.High.Value - bar.Close.Value)) / range;

        decimal volume = bar.Volume.Value;
        _moneyFlowVolumes.Add(multiplier * volume);
        _volumes.Add(volume);
        HasInputs = true;

        if (!_volumes.IsFull)
        {
            return;
        }

        decimal totalVolume = _volumes.Sum;
        Value = totalVolume == 0m ? 0m : _moneyFlowVolumes.Sum / totalVolume;
        IsInitialized = true;
    }

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Chaikin Money Flow requires bar high, low, close, and volume.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Chaikin Money Flow needs volume, which a quote does not carry.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Chaikin Money Flow is built from bars with high, low, close, and period volume.");

    public override void Reset()
    {
        base.Reset();
        _moneyFlowVolumes.Clear();
        _volumes.Clear();
        Value = 0m;
    }
}
