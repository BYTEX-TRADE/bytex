using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace BytexAgent.SessionBreakout;

/// <summary>Settings for <see cref="SessionBreakout"/>.</summary>
public sealed record SessionBreakoutConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public decimal TradeSize { get; init; } = 0.5m;

    public int SessionMinutes { get; init; } = 240;

    public int OpeningRangeMinutes { get; init; } = 30;

    public int AtrPeriod { get; init; } = 14;

    public decimal AtrStopMultiple { get; init; } = 2.5m;
}

/// <summary>
/// Opening range breakout inside a fixed session. The first bars of each session define a range;
/// once the range is set, a close above its high is the entry. The exit is the end of the session,
/// an ATR stop from the entry price, or the position is carried no further than the session.
/// Long only, one position at a time.
/// </summary>
public sealed class SessionBreakout : Strategy<SessionBreakoutConfig>
{
    private readonly AverageTrueRange _atr;
    private Instrument? _instrument;
    private long _sessionIndex = long.MinValue;
    private decimal _rangeHigh;
    private bool _rangeReady;
    private decimal _stopPrice;
    private bool _enteredThisSession;

    public SessionBreakout(SessionBreakoutConfig config)
        : base(config)
    {
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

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

        const long NanosPerMinute = 60_000_000_000L;
        long minute = bar.EventTime.Value / NanosPerMinute;
        long session = minute / Config.SessionMinutes;
        long minuteInSession = minute % Config.SessionMinutes;

        if (session != _sessionIndex)
        {
            _sessionIndex = session;
            _rangeHigh = 0m;
            _rangeReady = false;
            _enteredThisSession = false;
            if (Portfolio.IsNetLong(Config.MarketKey))
            {
                CloseAllPositions(Config.MarketKey);
            }
        }

        decimal close = bar.Close.Value;

        if (minuteInSession < Config.OpeningRangeMinutes)
        {
            if (bar.High.Value > _rangeHigh)
            {
                _rangeHigh = bar.High.Value;
            }

            if (minuteInSession == Config.OpeningRangeMinutes - 1)
            {
                _rangeReady = true;
            }

            return;
        }

        if (!_rangeReady)
        {
            _rangeReady = true;
        }

        if (Portfolio.IsFlat(Config.MarketKey))
        {
            if (!_enteredThisSession && close > _rangeHigh)
            {
                _enteredThisSession = true;
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
            }
        }
        else if (Portfolio.IsNetLong(Config.MarketKey))
        {
            if (close <= _stopPrice)
            {
                CloseAllPositions(Config.MarketKey);
            }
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
