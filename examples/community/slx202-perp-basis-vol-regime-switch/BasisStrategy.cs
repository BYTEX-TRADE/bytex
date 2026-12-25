using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.PerpBasisRegime;

/// <summary>Spot is a reference feed. The only traded instrument is the linear perpetual.</summary>
internal sealed class BasisStrategy : Strategy<BasisSettings>
{
    private readonly BasisWindow _window = new();
    private CryptoPerpetual? _contract;
    private long _slot;
    private long _lastPair;
    private decimal? _spot;
    private decimal? _perpetual;
    private long _eligible;
    private BasisMode _mode;
    private decimal _distance;
    private ClientOrderId? _stopId;

    public BasisStrategy(BasisSettings settings)
        : base(settings)
    {
    }

    private MarketKey Market => Config.Perpetual.MarketKey;

    private Position? Exposure => Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).SingleOrDefault();

    private Order? StopOrder => _stopId is { } id ? Cache.Order(id) : null;

    protected override void OnStart()
    {
        if (Cache.Instrument(Config.Spot.MarketKey) is not CurrencyPair spot ||
            Cache.Instrument(Market) is not CryptoPerpetual contract ||
            spot.BaseCurrency.Code != "ETH" || spot.QuoteCurrency.Code != "USDT" ||
            contract.BaseCurrency.Code != "ETH" || contract.QuoteCurrency.Code != "USDT" ||
            contract.SettlementCurrency.Code != "USDT" || contract.IsInverse || contract.Multiplier.Value != 1m)
        {
            throw new InvalidOperationException("Expected spot ETH and a linear, unit-multiplier ETH perpetual in USDT.");
        }

        if (Exposure is not null || WorkingOrders().Any())
        {
            throw new InvalidOperationException("This replay starts flat with no outstanding strategy orders.");
        }

        _contract = contract;
        SubscribeBars(Config.Spot);
        SubscribeBars(Config.Perpetual);
    }

    private IEnumerable<Order> WorkingOrders() =>
        Cache.OrdersOpen(marketKey: Market, strategyId: StrategyId)
            .Concat(Cache.OrdersInflight(marketKey: Market, strategyId: StrategyId));

    protected override void OnBar(Bar bar)
    {
        long time = bar.EventTime.Value;
        if (bar.IsRevision || bar.Close.Value <= 0m || time <= _lastPair || time < _slot ||
            (bar.CandleSeries != Config.Spot && bar.CandleSeries != Config.Perpetual))
        {
            return;
        }

        // Advancing the slot discards any unmatched older close. Never carry a stale quote forward.
        if (time > _slot)
        {
            _slot = time;
            _spot = null;
            _perpetual = null;
        }

        if (bar.CandleSeries == Config.Spot)
        {
            _spot ??= bar.Close.Value;
        }
        else
        {
            _perpetual ??= bar.Close.Value;
        }

        if (_spot is not { } spot || _perpetual is not { } perpetual)
        {
            return;
        }

        if (_lastPair != 0 && time - _lastPair != UnixNanos.NanosPerHour)
        {
            _window.Clear();
        }

        _lastPair = time;
        BasisSignal? signal = _window.Observe(spot, perpetual);
        if (WorkingOrders().Any(o => o.Type == OrderType.Market))
        {
            return;
        }

        if (Exposure is { } position)
        {
            string? reason = ExitReason(position, time, signal);
            if (reason is not null)
            {
                ClosePosition(position, tags: ["exit:" + reason]);
            }

            return;
        }

        if (time >= _eligible && signal is { } reading && !WorkingOrders().Any())
        {
            Enter(perpetual, reading);
        }
    }

    private string? ExitReason(Position position, long time, BasisSignal? signal)
    {
        if (StopOrder is not { IsOpen: true })
        {
            return "unprotected";
        }

        if (signal is not { } reading)
        {
            return "dataGap";
        }

        int limit = _mode == BasisMode.Fade ? Config.FadeHours : Config.TrendHours;
        if (time - position.TsOpened.Value >= limit * UnixNanos.NanosPerHour)
        {
            return "time";
        }

        int side = position.IsLong ? 1 : -1;
        if (_mode == BasisMode.Fade)
        {
            return side * reading.Z >= -0.25m ? "convergence" : null;
        }

        if (side * reading.Drift <= 0m)
        {
            return "driftReversal";
        }

        return side * reading.Z <= -1m ? "oppositeShock" : null;
    }

    private void Enter(decimal price, BasisSignal reading)
    {
        (BasisMode mode, int direction) = reading.Entry(Config);
        if (mode == BasisMode.Flat || _contract is not { } contract)
        {
            return;
        }

        decimal free = Cache.AccountForVenue(contract.Venue)?.BalanceFree(contract.SettlementCurrency)?.Amount ?? 0m;
        decimal tick = contract.PriceIncrement.Value;
        decimal distance = decimal.Ceiling(price * Math.Max(0.01m, 2.5m * reading.HourlyRms) / tick) * tick;
        decimal budget = Math.Min(free * 0.15m, Config.MaxNotional);
        budget = Math.Min(budget, contract.MaxNotional?.Amount ?? decimal.MaxValue);
        decimal size = Math.Min(free * Config.RiskFraction / distance, budget / price);
        Quantity quantity = contract.MakeQuantity(Math.Min(size, contract.MaxQuantity?.Value ?? decimal.MaxValue));
        if (quantity.IsZero || quantity.Value < (contract.MinQuantity?.Value ?? 0m) ||
            quantity.Value * price < (contract.MinNotional?.Amount ?? 0m))
        {
            return;
        }

        // A market fill can publish PositionOpened before SubmitOrder returns.
        _distance = distance;
        _mode = mode;
        OrderSide side = direction > 0 ? OrderSide.Buy : OrderSide.Sell;
        MarketOrder entry = OrderFactory.Market(Market, side, quantity, tags: ["basis:" + mode]);
        entry.SetSizingReferencePrice(price);
        SubmitOrder(entry);
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        if (e.MarketKey != Market || e.StrategyId != StrategyId || _contract is null || Exposure is not { } p)
        {
            return;
        }

        OrderSide side = p.IsLong ? OrderSide.Sell : OrderSide.Buy;
        Price trigger = _contract.MakePrice(p.AvgPxOpen + (p.IsLong ? -_distance : _distance));
        StopMarketOrder stop = OrderFactory.StopMarket(Market, side, p.Quantity, trigger,
            reduceOnly: true, tags: ["exit:hardStop"]);
        _stopId = stop.ClientOrderId;
        SubmitOrder(stop, p.Id);
    }

    protected override void OnPositionChanged(PositionChanged e)
    {
        if (e.MarketKey == Market && e.StrategyId == StrategyId && Exposure is { } p &&
            StopOrder is { IsOpen: true, IsPending: false } stop &&
            stop.Quantity.Value - stop.FilledQuantity.Value != p.Quantity.Value)
        {
            ModifyOrder(stop, quantity: new Quantity(stop.FilledQuantity.Value + p.Quantity.Value, p.Quantity.Precision));
        }
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        // The normal cancellation happens after the position closes. A lost stop while long
        // or short is different: request an immediate reduce-only exit, without opening a leg.
        if (e.ClientOrderId == _stopId &&
            e is OrderRejected or OrderDenied or OrderExpired or OrderCanceled or OrderModifyRejected &&
            Exposure is { } p && !WorkingOrders().Any(o => o.Type == OrderType.Market))
        {
            ClosePosition(p, tags: ["exit:protectionFailure"]);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Market || e.StrategyId != StrategyId)
        {
            return;
        }

        _eligible = e.EventTime.Value + Config.CooldownHours * UnixNanos.NanosPerHour;
        _mode = BasisMode.Flat;
        if (StopOrder is { IsOpen: true, IsPending: false } stop)
        {
            CancelOrder(stop);
        }

        _stopId = null;
    }

    protected override void OnStop()
    {
        if (_contract is not null && Exposure is { } p && !WorkingOrders().Any(o => o.Type == OrderType.Market))
        {
            ClosePosition(p, tags: ["exit:shutdown"]);
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _window.Clear();
        _contract = null;
        _slot = _lastPair = _eligible = 0;
        _spot = _perpetual = null;
        _distance = 0m;
        _mode = BasisMode.Flat;
        _stopId = null;
    }
}
