using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Floorkeeper.Strategies.Floor;

/// <summary>What every strategy here does the same way: reading what it holds, and sending an order.</summary>
public abstract class FloorStrategy<TConfig> : Strategy<TConfig>
    where TConfig : StrategyConfig
{
    protected FloorStrategy(TConfig config)
        : base(config)
    {
    }

    protected override void OnOrderRejected(OrderRejected e) => Log.LogError("order {Order} was rejected: {Reason}", e.ClientOrderId, e.Reason);

    protected override void OnOrderDenied(OrderDenied e) => Log.LogError("order {Order} was denied: {Reason}", e.ClientOrderId, e.Reason);

    /// <summary>
    /// The Engine carries an unfinished order on by itself, and a forced close is an order too. Waiting for both means a check never
    /// acts on half a position, and nothing gets in the way of a liquidation. Afterwards nothing is held, so nothing is ordered.
    /// </summary>
    protected bool IsAnOrderWorking() => Cache.OrdersOpen(strategyId: StrategyId).Count > 0 || Cache.OrdersInflight(strategyId: StrategyId).Count > 0;

    protected MarginAccount Account(Instrument instrument) =>
        Portfolio.Account(instrument.Venue) as MarginAccount ?? throw new InvalidOperationException($"{GetType().Name}: the venue must have a margin account.");

    protected (decimal Quantity, decimal Profit) Holding(Instrument instrument, Price price)
    {
        IReadOnlyList<Position> positions = Cache.PositionsOpen(marketKey: instrument.Id, strategyId: StrategyId);
        return (positions.Sum(position => position.SignedQuantity), positions.Sum(position => position.UnrealizedPnl(price).Amount));
    }

    protected void Send(Instrument instrument, OrderSide side, decimal quantity, bool reduceOnly = false)
    {
        if (quantity > 0m)
        {
            SubmitOrder(OrderFactory.Market(instrument.Id, side, instrument.MakeQuantity(quantity), reduceOnly: reduceOnly));
        }
    }
}
