using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Slx202.PerpHurstRegime;

internal sealed class RegimeAdapter(AdapterConfig config) : Strategy<AdapterConfig>(config)
{
    private const long Hour = UnixNanos.NanosPerHour;
    private MarketKey Market => Config.Hourly.MarketKey;
    private Instrument _instrument = null!;
    private RegimeModel _model = new();
    private Regime _entryMode;
    private decimal _distance;
    private decimal _exitLevel;
    private StopMarketOrder? _stop;
    private long _lastExit;
    private int _trendHours;
    private int _fadeHours;
    private int _breakouts;
    private int _fades;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Market) ?? throw new InvalidOperationException("Missing ETH perpetual.");
        if (_instrument is not CryptoPerpetual || _instrument.IsInverse || _instrument.Multiplier.Value != 1m ||
            Cache.PositionsOpen(marketKey: Market).Count != 0 || Cache.OrdersOpen(marketKey: Market).Count != 0)
        {
            throw new InvalidOperationException("Start with a flat, dedicated account and linear ETH contracts in ETH units.");
        }

        _model = new RegimeModel();
        _stop = null;
        _lastExit = 0;
        _trendHours = _fadeHours = _breakouts = _fades = 0;
        SubscribeBars(Config.Hourly);
        SubscribeBars(Config.FourHourly);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.CandleSeries == Config.FourHourly)
        {
            _model.RecordRange(bar);
        }
        else if (bar.CandleSeries == Config.Hourly)
        {
            _model.CheckHour(bar);
            // Trade on t-1. The 4h signal is consumed at most once, at 4k+1. At 4k the
            // 4h callback can be on either side of this one without changing any decision.
            Decide(bar.EventTime.Value);
            _model.RecordHour(bar);
        }
    }

    private void Decide(long now)
    {
        Regime mode = _model.Mode;
        if (now < Config.FlattenAt)
        {
            _trendHours += mode == Regime.Trend ? 1 : 0;
            _fadeHours += mode == Regime.Fade ? 1 : 0;
        }

        Position? position = Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).SingleOrDefault();
        if (position is not null)
        {
            string? reason = ExitReason(position, now);
            if (reason is not null)
            {
                ClosePosition(position, tags: [reason], timeInForce: TimeInForce.Ioc);
            }

            return;
        }

        // A resting stop may have executed inside this very candle. Never reverse into its close.
        if (now >= Config.FlattenAt || mode == Regime.Waiting || _lastExit > now - Hour ||
            Cache.OrdersOpen(marketKey: Market, strategyId: StrategyId).Count != 0)
        {
            return;
        }

        int direction = mode == Regime.Trend
            ? (_model.IsRangeDecision ? _model.BreakDirection : 0)
            : _model.FadeDirection;
        if (direction == 0 || _model.Atr <= 0)
        {
            return;
        }

        decimal price = _model.Close;
        decimal tick = _instrument.PriceIncrement.Value;
        decimal atrMultiple = mode == Regime.Trend ? 3m : 2m;
        _distance = decimal.Ceiling(atrMultiple * _model.Atr / tick) * tick;
        decimal unitRisk = _distance + 2 * (price * _instrument.TakerFee + tick);
        Quantity size = _instrument.MakeQuantity(Math.Min(Config.RiskBudgetUsdt / unitRisk, Config.ExposureCapUsdt / price));
        if (size.Value <= 0 || size.Value < (_instrument.MinQuantity?.Value ?? 0) ||
            size.Value * price < (_instrument.MinNotional?.Amount ?? 0) || _distance >= price)
        {
            return;
        }

        // Publish the intent before submitting: this venue can synchronously deliver the fill.
        _entryMode = mode;
        _exitLevel = mode == Regime.Trend ? _model.BrokenLevel : _model.Center;
        OrderSide side = direction > 0 ? OrderSide.Buy : OrderSide.Sell;
        MarketOrder entry = OrderFactory.Market(Market, side, size, TimeInForce.Ioc,
            tags: [mode == Regime.Trend ? "break-4h" : "fade-1h"]);
        entry.SetSizingReferencePrice(price);
        SubmitOrder(entry);
    }

    private string? ExitReason(Position position, long now)
    {
        if (now >= Config.FlattenAt)
        {
            return "cutoff";
        }

        if (_stop is not { IsOpen: true } || _stop.LeavesQuantity.Value < position.Quantity.Value)
        {
            return "protection-missing";
        }

        if (_model.Mode != _entryMode)
        {
            return "regime-change";
        }

        bool trend = _entryMode == Regime.Trend;
        if (now - position.TsOpened.Value >= (trend ? 48 : 12) * Hour)
        {
            return "time-limit";
        }

        decimal distance = (position.IsLong ? 1 : -1) * (_model.Close - _exitLevel);
        if (trend)
        {
            return _model.IsRangeDecision && distance <= 0 ? "failed-break" : null;
        }

        return distance >= 0 ? "center" : null;
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        _breakouts += _entryMode == Regime.Trend ? 1 : 0;
        _fades += _entryMode == Regime.Fade ? 1 : 0;
        bool buy = e.Side == PositionSide.Long;
        Price trigger = _instrument.MakePrice(e.AvgPxOpen + (buy ? -_distance : _distance));
        _stop = OrderFactory.StopMarket(Market, buy ? OrderSide.Sell : OrderSide.Buy, e.Quantity,
            trigger, reduceOnly: true, tags: ["atr-cap"]);
        SubmitOrder(_stop, e.PositionId);
    }

    protected override void OnPositionChanged(PositionChanged e)
    {
        if (_stop is { IsOpen: true, IsPending: false } stop && stop.LeavesQuantity != e.Quantity)
        {
            ModifyOrder(stop, quantity: stop.FilledQuantity + e.Quantity);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        _lastExit = e.EventTime.Value;
        if (_stop is { IsOpen: true, IsPending: false } stop)
        {
            CancelOrder(stop);
        }

        _stop = null;
    }

    protected override void OnOrderDenied(OrderDenied e) => CheckProtection(e.ClientOrderId);

    protected override void OnOrderRejected(OrderRejected e) => CheckProtection(e.ClientOrderId);

    private void CheckProtection(ClientOrderId id)
    {
        if (_stop?.ClientOrderId == id)
        {
            _stop = null;
            CloseAllPositions(Market, tags: ["stop-refused"]);
        }
    }

    protected override void OnStop()
    {
        CancelAllOrders(Market);
        CloseAllPositions(Market, tags: ["shutdown"]);
        Log.LogInformation("Classified hours: {Trend} trend, {Fade} fade. Opened {Breakouts} breakouts and {Fades} fades.",
            _trendHours, _fadeHours, _breakouts, _fades);
    }
}
