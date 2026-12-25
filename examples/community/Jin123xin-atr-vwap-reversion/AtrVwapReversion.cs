using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.AtrVwapReversion;

public sealed record AtrVwapReversionConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
    public int AtrPeriod { get; init; } = 14;
    public decimal DeviationMultiple { get; init; } = 4m;
    public decimal VolumeMultiple { get; init; } = 3m;
    public int VolumeWindow { get; init; } = 20;
    public decimal StopMultiple { get; init; } = 1.5m;
    public decimal TradeSize { get; init; } = 0.1m;
}

/// <summary>
/// Mean reversion to the session VWAP. When price stretches more than
/// DeviationMultiple ATRs below VWAP on a volume spike (bar volume at least
/// VolumeMultiple times the trailing average), buy the dislocation; exit
/// when price recovers to VWAP + 0.5 ATR, or stop out StopMultiple ATRs below entry.
/// Long-only so it runs unchanged on a cash account.
/// </summary>
public sealed class AtrVwapReversion : Strategy<AtrVwapReversionConfig>
{
    private readonly VolumeWeightedAveragePrice _vwap = new();
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _volumes = new();
    private Instrument? _instrument;
    private decimal _entryPrice;
    private decimal _stopPrice;

    public AtrVwapReversion(AtrVwapReversionConfig config) : base(config)
        => _atr = new AverageTrueRange(config.AtrPeriod);

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }
        RegisterIndicatorForBars(Config.CandleSeries, _vwap);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_atr.IsInitialized || _atr.Value <= 0m)
        {
            return;
        }
        decimal close = bar.Close.Value;
        decimal avgVolume = _volumes.Count == Config.VolumeWindow ? _volumes.Average() : 0m;
        _volumes.Enqueue(bar.Volume.Value);
        if (_volumes.Count > Config.VolumeWindow) _volumes.Dequeue();

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            if (close >= _vwap.Value + 0.5m * _atr.Value || close <= _stopPrice)
            {
                CloseAllPositions(Config.MarketKey);
            }
            return;
        }
        if (!Portfolio.IsFlat(Config.MarketKey) || avgVolume <= 0m)
        {
            return;
        }
        bool stretched = close < _vwap.Value - Config.DeviationMultiple * _atr.Value;
        bool volumeSpike = bar.Volume.Value >= Config.VolumeMultiple * avgVolume;
        if (stretched && volumeSpike)
        {
            _entryPrice = close;
            _stopPrice = close - Config.StopMultiple * _atr.Value;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
        }
    }

    protected override void OnOrderFilled(OrderFilled e) =>
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

    protected override void OnStop()
    {
        if (_instrument is null) return;
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}
