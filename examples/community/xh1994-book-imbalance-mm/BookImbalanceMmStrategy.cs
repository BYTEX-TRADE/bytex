using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Xh1994.BookImbalanceMm;

/// <summary>
/// Configuration for <see cref="BookImbalanceMmStrategy"/>.
/// </summary>
public sealed record BookImbalanceMmConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public int DepthLevels { get; init; } = 5;

    public int ImbalanceEmaPeriod { get; init; } = 4;

    public int MidEmaPeriod { get; init; } = 24;

    public int VolatilityWindow { get; init; } = 24;

    public decimal EntryImbalance { get; init; } = 0.32m;

    public decimal ConfirmedImbalance { get; init; } = 0.22m;

    public decimal ExitImbalanceFlip { get; init; } = -0.30m;

    public decimal EmergencyFlipThreshold { get; init; } = -0.58m;

    public decimal OrderSizeBtc { get; init; } = 0.25m;

    public decimal MaxInventoryBtc { get; init; } = 0.50m;

    public int MinSpreadTicks { get; init; } = 4;

    public int MaxSpreadTicks { get; init; } = 120;

    public int RequoteDriftTicks { get; init; } = 25;

    public decimal MaxMeanStepVolatilityUsdt { get; init; } = 65m;

    public decimal TrendPullbackAllowanceUsdt { get; init; } = 80m;

    public decimal MinFeeCoverBps { get; init; } = 6m;

    public decimal TargetProfitBps { get; init; } = 22m;

    public decimal StopLossBps { get; init; } = 22m;

    public int MaxHoldUpdates { get; init; } = 48;

    public int CooldownUpdates { get; init; } = 10;

    public decimal MaxSessionDrawdownUsdt { get; init; } = 1_500m;
}

/// <summary>
/// Multi-level L2 order-book imbalance passive liquidity strategy.
/// Uses <see cref="BookImbalance"/> registered as an <c>IOrderBookIndicator</c> alongside
/// spread, micro-volatility, trend-anchor, fee-cover, inventory-cap, and adverse-excursion gates,
/// reading live inventory cost basis directly from <c>Cache.PositionsOpen</c>.
/// </summary>
public sealed class BookImbalanceMmStrategy : Strategy<BookImbalanceMmConfig>
{
    private readonly BookImbalance _bookImbalance;
    private readonly ExponentialMovingAverage _imbalanceEma;
    private readonly ExponentialMovingAverage _midEma;
    private readonly RollingWindow _absMidChanges;

    private Instrument? _instrument;
    private decimal? _previousMid;
    private int _updatesInPosition;
    private int _cooldownRemaining;
    private decimal _peakEquityUsdt;
    private bool _circuitBroken;

    public BookImbalanceMmStrategy(BookImbalanceMmConfig config)
        : base(config)
    {
        _bookImbalance = new BookImbalance(config.DepthLevels);
        _imbalanceEma = new ExponentialMovingAverage(config.ImbalanceEmaPeriod);
        _midEma = new ExponentialMovingAverage(config.MidEmaPeriod);
        _absMidChanges = new RollingWindow(config.VolatilityWindow);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForOrderBook(Config.MarketKey, _bookImbalance);
        SubscribeOrderBookDeltas(Config.MarketKey, BookType.L2, Config.DepthLevels);
    }

    protected override void OnOrderBookDeltas(OrderBookDeltas deltas)
    {
        if (_instrument is null || _circuitBroken || !_bookImbalance.IsInitialized)
        {
            return;
        }

        OrderBook? book = Cache.OrderBook(Config.MarketKey);
        if (book is null
            || book.BestBidPrice is not { } bestBidPrice
            || book.BestAskPrice is not { } bestAskPrice
            || book.BidLevelCount < Config.DepthLevels
            || book.AskLevelCount < Config.DepthLevels)
        {
            return;
        }

        decimal bid = bestBidPrice.Value;
        decimal ask = bestAskPrice.Value;
        if (ask <= bid)
        {
            return;
        }

        decimal mid = (bid + ask) / 2m;
        decimal spread = ask - bid;
        decimal tick = _instrument.PriceIncrement.Value;

        if (_previousMid is { } prevMid)
        {
            _absMidChanges.Add(Math.Abs(mid - prevMid));
        }

        _previousMid = mid;
        _midEma.UpdateRaw(mid);
        _imbalanceEma.UpdateRaw(_bookImbalance.Value);

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        if (CheckSessionDrawdown(mid))
        {
            return;
        }

        decimal netPosition = Portfolio.NetPosition(Config.MarketKey);
        decimal minOrderQty = _instrument.MinQuantity?.Value ?? 0m;
        if (netPosition >= minOrderQty)
        {
            _updatesInPosition++;
            if (ManageLongInventory(netPosition, bid, ask, mid, tick))
            {
                return;
            }
        }
        else
        {
            _updatesInPosition = 0;
            CancelOpenSideOrders(OrderSide.Sell);
        }

        if (!_midEma.IsInitialized || !_imbalanceEma.IsInitialized || !_absMidChanges.IsFull)
        {
            return;
        }

        EvaluatePassiveBuyEntry(netPosition, bid, spread, mid, tick);
    }

    private bool CheckSessionDrawdown(decimal midPrice)
    {
        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        if (account is null || _instrument is null)
        {
            return false;
        }

        decimal usdtTotal = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal btcTotal = account.BalanceTotal(_instrument.BaseCurrency)?.Amount ?? 0m;
        decimal markToMarketUsdt = usdtTotal + (btcTotal * midPrice);

        if (markToMarketUsdt > _peakEquityUsdt)
        {
            _peakEquityUsdt = markToMarketUsdt;
        }

        if (_peakEquityUsdt - markToMarketUsdt >= Config.MaxSessionDrawdownUsdt)
        {
            _circuitBroken = true;
            Log.LogWarning(
                "Session drawdown circuit breaker triggered: peak {Peak} USDT, current {Current} USDT.",
                _peakEquityUsdt,
                markToMarketUsdt);
            CancelAllOrders(Config.MarketKey);
            if (Portfolio.NetPosition(Config.MarketKey) >= (_instrument.MinQuantity?.Value ?? 0m))
            {
                CloseAllPositions(Config.MarketKey);
            }

            return true;
        }

        return false;
    }

    private bool ManageLongInventory(decimal netPosition, decimal bid, decimal ask, decimal mid, decimal tick)
    {
        if (_instrument is null)
        {
            return false;
        }

        IReadOnlyList<Position> openPositions = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId);
        decimal referenceEntry = openPositions.Count > 0 && openPositions[0].AvgPxOpen > 0m
            ? openPositions[0].AvgPxOpen
            : mid;

        decimal stopPrice = referenceEntry * (1m - (Config.StopLossBps / 10_000m));
        bool stopTriggered = bid <= stopPrice;
        bool emergencyFlip = _bookImbalance.Value <= Config.EmergencyFlipThreshold
            && mid <= referenceEntry * (1m - (Config.MinFeeCoverBps / 10_000m));
        bool timeStopTriggered = _updatesInPosition >= Config.MaxHoldUpdates && mid <= referenceEntry;

        if (stopTriggered || emergencyFlip || timeStopTriggered)
        {
            CancelAllOrders(Config.MarketKey);
            CloseAllPositions(Config.MarketKey);
            _cooldownRemaining = Config.CooldownUpdates;
            _updatesInPosition = 0;
            return true;
        }

        decimal feeCoverAligned = AlignUpToTick(referenceEntry * (1m + (Config.MinFeeCoverBps / 10_000m)), tick);
        decimal targetAligned = AlignUpToTick(referenceEntry * (1m + (Config.TargetProfitBps / 10_000m)), tick);
        decimal desiredAsk = _bookImbalance.Value <= Config.ExitImbalanceFlip
            ? Math.Max(ask, feeCoverAligned)
            : Math.Max(ask, targetAligned);

        IReadOnlyList<Order> openSells = Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId, side: OrderSide.Sell);
        if (openSells.Count > 0)
        {
            Order workingSell = openSells[0];
            bool sizeMismatch = workingSell.LeavesQuantity.Value != netPosition;
            bool priceDrifted = workingSell.Price is { } workingSellPx
                && Math.Abs(workingSellPx.Value - desiredAsk) >= Config.RequoteDriftTicks * tick;

            if (!sizeMismatch && !priceDrifted)
            {
                return false;
            }

            CancelOrders(openSells);
        }

        LimitOrder exitLimit = OrderFactory.Limit(
            Config.MarketKey,
            OrderSide.Sell,
            _instrument.MakeQuantity(netPosition),
            _instrument.MakePrice(desiredAsk),
            postOnly: true,
            tags: ["MAKER_EXIT"]);
        SubmitOrder(exitLimit);
        return false;
    }

    private void EvaluatePassiveBuyEntry(decimal netPosition, decimal bid, decimal spread, decimal mid, decimal tick)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal minSpread = Config.MinSpreadTicks * tick;
        decimal maxSpread = Config.MaxSpreadTicks * tick;
        bool spreadAcceptable = spread >= minSpread && spread <= maxSpread;
        bool volatilityAcceptable = _absMidChanges.Average <= Config.MaxMeanStepVolatilityUsdt;
        bool trendAcceptable = mid >= _midEma.Value - Config.TrendPullbackAllowanceUsdt;
        bool bullishImbalance = _bookImbalance.Value >= Config.EntryImbalance
            && _imbalanceEma.Value >= Config.ConfirmedImbalance;

        decimal remainingRoom = Config.MaxInventoryBtc - Math.Max(0m, netPosition);
        decimal minEntryClip = Math.Max(_instrument.MinQuantity?.Value ?? 0m, Config.OrderSizeBtc * 0.5m);
        bool canQuoteBuy = _cooldownRemaining == 0
            && spreadAcceptable
            && volatilityAcceptable
            && trendAcceptable
            && bullishImbalance
            && remainingRoom >= minEntryClip;

        IReadOnlyList<Order> openBuys = Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId, side: OrderSide.Buy);
        if (!canQuoteBuy)
        {
            if (openBuys.Count > 0 && (_bookImbalance.Value < 0m || !spreadAcceptable || !volatilityAcceptable || _cooldownRemaining > 0))
            {
                CancelOrders(openBuys);
            }

            return;
        }

        decimal clipBtc = Math.Min(Config.OrderSizeBtc, remainingRoom);
        if (clipBtc <= 0m)
        {
            return;
        }

        if (openBuys.Count > 0)
        {
            Order workingBuy = openBuys[0];
            if (workingBuy.Price is { } workingBuyPx
                && Math.Abs(workingBuyPx.Value - bid) < Config.RequoteDriftTicks * tick)
            {
                return;
            }

            CancelOrders(openBuys);
        }

        LimitOrder entryLimit = OrderFactory.Limit(
            Config.MarketKey,
            OrderSide.Buy,
            _instrument.MakeQuantity(clipBtc),
            _instrument.MakePrice(bid),
            postOnly: true,
            tags: ["MAKER_IMBALANCE_ENTRY"]);
        SubmitOrder(entryLimit);
    }

    private void CancelOpenSideOrders(OrderSide side)
    {
        IReadOnlyList<Order> open = Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId, side: side);
        if (open.Count > 0)
        {
            CancelOrders(open);
        }
    }

    private static decimal AlignUpToTick(decimal price, decimal tick)
    {
        if (tick <= 0m)
        {
            return price;
        }

        decimal steps = Math.Ceiling(price / tick);
        return steps * tick;
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        _updatesInPosition = 0;
        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownRemaining = Config.CooldownUpdates;
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }
}
