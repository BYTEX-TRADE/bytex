using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;

namespace Bytex.Backtest;

/// <summary>Paper and a terminal backtest use the same commands. Only Paper recovery wraps their dispatch.</summary>
internal static class PaperShutdown
{
    internal static void Flatten(Strategy strategy, TradingRuntime runtime, bool cancelOrders, bool closePositions,
        Action<SubmitOrder, Action>? recovery = null) =>
        Flatten(strategy.StrategyId, strategy.Config, runtime, cancelOrders, closePositions, recovery);

    internal static void FlattenExternal(TradingRuntime runtime, bool cancelOrders = true, bool closePositions = true,
        Action<SubmitOrder, Action>? recovery = null)
    {
        if (runtime.ModuleHost.Strategy(StrategyId.External) is null)
        {
            Flatten(StrategyId.External, null, runtime, cancelOrders, closePositions, recovery);
        }
    }

    private static void Flatten(StrategyId owner, StrategyConfig? config, TradingRuntime runtime, bool cancelOrders,
        bool closePositions, Action<SubmitOrder, Action>? recovery)
    {
        ModuleHostId moduleHostId = runtime.ModuleHostId;
        UnixNanos now = runtime.Clock.Timestamp;
        if (cancelOrders)
        {
            foreach (MarketKey marketKey in runtime.OrderPolicy.OrdersForFlatten().Where(order => order.StrategyId == owner)
                .Select(order => order.MarketKey).Distinct().ToList())
            {
                runtime.MessageBus.Send(Endpoints.OrderPolicyExecute,
                    new CancelAllOrders(moduleHostId, owner, marketKey, null, null, Guid.NewGuid(), now));
            }
        }

        if (closePositions)
        {
            StrategyId idOwner = config?.OrderIdTag is { } tag ? new StrategyId($"{owner.Value.Split('-')[0]}-{tag}") : owner;
            OrderFactory factory = new(moduleHostId, owner, runtime.Clock, runtime.Cache.Orders(strategyId: owner).Count + 1000,
                useHyphens: config?.UseHyphensInClientOrderIds ?? true, idOwner: idOwner) { OwnershipCache = runtime.Cache };
            bool halted = runtime.OrderPolicy.TradingState == TradingState.Halted;
            try
            {
                if (halted)
                {
                    runtime.OrderPolicy.SetTradingState(TradingState.Reducing);
                }

                foreach (Position position in runtime.Cache.PositionsOpen(strategyId: owner))
                {
                    // A close-only retry can arrive before the first acknowledgement or
                    // between fills. A cancel-and-close sweep replaces the old order.
                    if (!cancelOrders && runtime.Cache.OrdersForPosition(position.Id).Any(order =>
                        order is MarketOrder && order.IsReduceOnly && !order.IsQuoteQuantity && !order.IsClosed &&
                        order.Status != OrderStatus.PendingCancel && !runtime.Cache.IsOrderPendingCancelLocal(order.ClientOrderId) &&
                        position.IsOppositeSide(order.Side) && order.LeavesQuantity >= position.Quantity &&
                        order.Tags.Contains("SHUTDOWN")))
                    {
                        continue;
                    }

                    ClosePosition(runtime, factory, position, recovery);
                }
            }
            finally
            {
                if (halted)
                {
                    runtime.OrderPolicy.SetTradingState(TradingState.Halted);
                }
            }
        }
    }

    internal static MarketOrder ClosePosition(TradingRuntime runtime, OrderFactory factory, Position position,
        Action<SubmitOrder, Action>? recovery)
    {
        MarketOrder order = factory.Market(position.MarketKey, position.Side.ClosingSide(), position.Quantity, reduceOnly: true, tags: ["SHUTDOWN"]);
        runtime.Cache.AddOrder(order, position.Id);
        var command = new SubmitOrder(runtime.ModuleHostId, position.StrategyId, order, position.Id, null, null, Guid.NewGuid(), runtime.Clock.Timestamp);
        void Dispatch() => runtime.OrderPolicy.SubmitShutdownClose(command);
        if (recovery is null) { Dispatch(); }
        else { recovery(command, Dispatch); }
        return order;
    }
}
