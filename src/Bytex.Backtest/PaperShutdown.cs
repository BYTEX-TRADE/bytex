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
        Flatten(strategy.StrategyId, strategy.Config, runtime, cancelOrders, closePositions,
            recovery is null ? null : _ => recovery);

    internal static void Flatten(Strategy strategy, TradingRuntime runtime, bool cancelOrders, bool closePositions,
        Func<Venue, Action<SubmitOrder, Action>?>? recoveryForVenue) =>
        Flatten(strategy.StrategyId, strategy.Config, runtime, cancelOrders, closePositions, recoveryForVenue);

    internal static void FlattenExternal(TradingRuntime runtime)
    {
        if (runtime.ModuleHost.Strategy(StrategyId.External) is null)
        {
            Flatten(StrategyId.External, null, runtime, true, true, null);
        }
    }

    private static void Flatten(StrategyId owner, StrategyConfig? config, TradingRuntime runtime, bool cancelOrders,
        bool closePositions, Func<Venue, Action<SubmitOrder, Action>?>? recoveryForVenue)
    {
        ModuleHostId moduleHostId = runtime.ModuleHostId;
        UnixNanos now = runtime.Clock.Timestamp;
        if (cancelOrders)
        {
            foreach (MarketKey marketKey in runtime.Cache.OrdersOpen(strategyId: owner)
                .Concat(runtime.Cache.OrdersEmulated(strategyId: owner)).Select(o => o.MarketKey).Distinct().ToList())
            {
                runtime.MessageBus.Send(Endpoints.OrderPolicyExecute,
                    new CancelAllOrders(moduleHostId, owner, marketKey, null, null, Guid.NewGuid(), now));
            }
        }

        if (closePositions)
        {
            StrategyId idOwner = config?.OrderIdTag is { } tag ? new StrategyId($"{owner.Value.Split('-')[0]}-{tag}") : owner;
            OrderFactory factory = new(moduleHostId, owner, runtime.Clock, runtime.Cache.Orders(strategyId: owner).Count + 1000,
                useHyphens: config?.UseHyphensInClientOrderIds ?? true, idOwner: idOwner);
            bool halted = runtime.OrderPolicy.TradingState == TradingState.Halted;
            try
            {
                if (halted)
                {
                    runtime.OrderPolicy.SetTradingState(TradingState.Reducing);
                }

                foreach (Position position in runtime.Cache.PositionsOpen(strategyId: owner))
                {
                    ClosePosition(runtime, factory, position, recoveryForVenue?.Invoke(position.MarketKey.Venue));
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
        void Dispatch() => runtime.MessageBus.Send(Endpoints.OrderPolicyExecute, command);
        if (recovery is null) { Dispatch(); }
        else { recovery(command, Dispatch); }
        return order;
    }
}
