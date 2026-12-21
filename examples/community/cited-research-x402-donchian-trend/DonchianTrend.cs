using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace BytexAgent.DonchianTrend;

/// <summary>Settings for <see cref="DonchianTrend"/>.</summary>
public sealed record DonchianTrendConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public decimal TradeSize { get; init; } = 0.5m;

    public int EntryLookback { get; init; } = 60;

    public int ExitLookback { get; init; } = 20;

    public int AtrPeriod { get; init; } = 14;

    public decimal AtrStopMultiple { get; init; } = 3m;
}

/// <summary>
/// Channel trend following. A close above the highest high of the last
/// <see cref="DonchianTrendConfig.EntryLookback"/> bars buys; the position is closed on a close below
/// the lowest low of the last <see cref="DonchianTrendConfig.ExitLookback"/> bars, or on an ATR stop
/// from the entry price. Long only, one position at a time.
/// </summary>
public sealed class DonchianTrend : Strategy<DonchianTrendConfig>
{
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _highs = new();
    private readonly Queue<decimal> _lows = new();
    private Instrument? _instrument;
    private decimal _stopPrice;

    public DonchianTrend(DonchianTrendConfig config)
        : base(config)
    {
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    private int Window => Math.Max(Config.EntryLookback, Config.ExitLookback);

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_atr.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;
        bool ready = _highs.Count >= Window;
        decimal entryHigh = ready ? _highs.Take(Config.EntryLookback).Max() : 0m;
        decimal exitLow = ready ? _lows.Take(Config.ExitLookback).Min() : 0m;

        if (Portfolio.IsFlat(Config.MarketKey))
        {
            if (ready && close > entryHigh)
            {
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
            }
        }
        else if (Portfolio.IsNetLong(Config.MarketKey))
        {
            bool channelExit = ready && close < exitLow;
            bool stopped = close <= _stopPrice;
            if (channelExit || stopped)
            {
                CloseAllPositions(Config.MarketKey);
            }
        }

        _highs.Enqueue(bar.High.Value);
        _lows.Enqueue(bar.Low.Value);
        while (_highs.Count > Window)
        {
            _highs.Dequeue();
            _lows.Dequeue();
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide is { } side && side == OrderSide.Buy && _atr.Value > 0m)
        {
            _stopPrice = e.LastPx.Value - (Config.AtrStopMultiple * _atr.Value);
            Log.LogInformation("Long {Qty} at {Px}, stop {Stop}", e.LastQty, e.LastPx.Value, _stopPrice);
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}
