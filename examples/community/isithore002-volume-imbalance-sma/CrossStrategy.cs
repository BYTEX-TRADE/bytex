using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Trading;
using Bytex.Core.Plugins;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace VolumeImbalanceAudit;

public sealed record CrossConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
}
public sealed class AuditPlugin : IPlugin
{
    public string Id => "volume-imbalance-audit";
    public string Version => "0.2";
    public void Register(IPluginRegistry registry) { }
}
public sealed class CrossStrategy(CrossConfig config) : Strategy<CrossConfig>(config)
{
    private const int MaximumRecoveryAttempts = 3;
    private readonly SimpleMovingAverage fast = new(2);
    private readonly SimpleMovingAverage slow = new(3);
    private Instrument instrument = null!;
    private int previous;
    private bool seen;
    private bool closing;
    private bool halted;
    private bool recoveryRequested;
    private bool recoverySubscribed;
    private int recoveryAttempts;
    private long? lastRecoveryTime;


    protected override void OnStart()
    {
        instrument = Cache.Instrument(Config.MarketKey) ?? throw new InvalidOperationException("Instrument missing.");
        RegisterIndicatorForBars(Config.CandleSeries, fast);
        RegisterIndicatorForBars(Config.CandleSeries, slow);
        SubscribeBars(Config.CandleSeries);
        SubscribeTradeTicks(Config.MarketKey);
        SubscribeQuoteTicks(Config.MarketKey);
    }

    private IReadOnlyList<Order> ActiveOrders() =>
        Cache.Orders(marketKey: Config.MarketKey, strategyId: StrategyId).Where(o => !o.IsClosed).ToArray();

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision) return;
        int sign = fast.Value.CompareTo(slow.Value);
        bool up = slow.IsInitialized && seen && previous <= 0 && sign > 0;
        bool down = slow.IsInitialized && seen && previous >= 0 && sign < 0;
        if (slow.IsInitialized && sign != 0) { previous = sign; seen = true; }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"AUDIT_FRAME,{bar.EventTime.Value},{bar.CreatedTime.Value},{bar.Close.Value},{fast.Value},{slow.Value},{(up ? "up" : down ? "down" : "")}"));
        if (up && !halted && !closing && Portfolio.IsFlat(instrument.Id) && ActiveOrders().Count == 0)
        {
            var order = OrderFactory.Market(instrument.Id, OrderSide.Buy, instrument.MakeQuantity(.1m));

            SubmitOrder(order);
        }
        if (down && !halted && !closing && Portfolio.IsNetLong(instrument.Id))
        {
            closing = true;
            CancelAllOrders(instrument.Id);
            CloseAllPositions(instrument.Id, tags: ["exit:signal"]);
        }
    }

    private static bool IsProtection(Order order) =>
        order.Tags.Contains("exit:stop") || order.Tags.Contains("exit:target");

    private void RequestRecovery(string reason)
    {
        halted = true;
        if (!Portfolio.IsNetLong(instrument.Id)) return;
        closing = true;
        recoveryRequested = true;
        Log.LogWarning("Execution safety: {Reason}; entries halted, residual exposure requires close", reason);
        if (!recoverySubscribed)
        {
            recoverySubscribed = true;
            SubscribeOrderBook(Config.MarketKey);
        }
    }

    private void ObserveTerminalOrder(ClientOrderId id, bool rejected)
    {
        var order = Cache.Order(id);

        if (order is null || !Portfolio.IsNetLong(instrument.Id)) return;
        bool unexpectedProtection = IsProtection(order) && (!closing || rejected);
        bool incompleteMarketExit = order.IsReduceOnly && order.Type == OrderType.Market;
        if (unexpectedProtection || incompleteMarketExit) RequestRecovery($"order {id} {order.Status}");
    }

    protected override void OnOrderRejected(OrderRejected e) => ObserveTerminalOrder(e.ClientOrderId, true);
    protected override void OnOrderDenied(OrderDenied e) => ObserveTerminalOrder(e.ClientOrderId, true);
    protected override void OnOrderCanceled(OrderCanceled e) => ObserveTerminalOrder(e.ClientOrderId, false);
    protected override void OnOrderExpired(OrderExpired e) => ObserveTerminalOrder(e.ClientOrderId, false);
    protected override void OnOrderModifyRejected(OrderModifyRejected e)
    {
        if (Cache.Order(e.ClientOrderId) is { } order && IsProtection(order))
            RequestRecovery($"protection amendment rejected {e.ClientOrderId}");
    }
    protected override void OnOrderCancelRejected(OrderCancelRejected e)
    {
        var order = Cache.Order(e.ClientOrderId);
        if (order is not null && !order.IsClosed && Portfolio.IsNetLong(instrument.Id))
            RequestRecovery($"cancellation rejected {e.ClientOrderId}");
    }

    // Recover only on a later observable event and never submit a second market close while one is outstanding.
    protected override void OnTradeTick(TradeTick tick) => TryRecovery(tick.EventTime.Value);
    protected override void OnQuoteTick(QuoteTick tick) => TryRecovery(tick.EventTime.Value);
    protected override void OnOrderBook(OrderBook book) => TryRecovery(Clock.Timestamp.Value);

    private void TryRecovery(long time)
    {
        if (!recoveryRequested || !Portfolio.IsNetLong(instrument.Id) || recoveryAttempts >= MaximumRecoveryAttempts ||
            lastRecoveryTime == time || ActiveOrders().Any(o => o.IsReduceOnly && o.Type == OrderType.Market)) return;
        lastRecoveryTime = time;
        recoveryAttempts++;
        Log.LogWarning("Execution safety recovery attempt {Attempt} of {Maximum}", recoveryAttempts, MaximumRecoveryAttempts);
        CancelAllOrders(instrument.Id, side: OrderSide.Buy);
        CloseAllPositions(instrument.Id, tags: ["exit:recovery"]);
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        SubmitOrder(OrderFactory.StopMarket(instrument.Id, OrderSide.Sell, e.Quantity, instrument.MakePrice(e.AvgPxOpen * .96m), reduceOnly: true, tags: ["exit:stop"]));
        if (!halted && Portfolio.IsNetLong(instrument.Id))
            SubmitOrder(OrderFactory.Limit(instrument.Id, OrderSide.Sell, e.Quantity, instrument.MakePrice(e.AvgPxOpen * 1.10m), reduceOnly: true, tags: ["exit:target"]));
    }
    protected override void OnPositionChanged(PositionChanged e)
    {
        foreach (var order in Cache.OrdersOpen(marketKey: instrument.Id, strategyId: StrategyId, side: OrderSide.Sell))
        {
            if (IsProtection(order) && order.IsReduceOnly && !order.IsPending && order.LeavesQuantity != e.Quantity)
                ModifyOrder(order, quantity: instrument.MakeQuantity(order.FilledQuantity.Value + e.Quantity.Value));
        }
    }
    protected override void OnPositionClosed(PositionClosed e)
    {
        closing = true;
        recoveryRequested = false;
        CancelAllOrders(instrument.Id);
        closing = false;
    }
    protected override void OnStop()
    {
        closing = true;
        CancelAllOrders(instrument.Id);
        if (!halted && Portfolio.IsNetLong(instrument.Id) &&
            !ActiveOrders().Any(o => o.IsReduceOnly && o.Type == OrderType.Market))
            CloseAllPositions(instrument.Id);
        if (Portfolio.IsNetLong(instrument.Id))
            Log.LogWarning("Execution safety: residual position at strategy stop; inspect engine terminal result");
    }
}