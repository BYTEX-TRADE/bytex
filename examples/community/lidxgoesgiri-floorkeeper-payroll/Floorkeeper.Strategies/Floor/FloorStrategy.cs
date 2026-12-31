using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Floorkeeper.Strategies.Floor;

/// <summary>The part of a guard that does not depend on what it guards: sending an order, and keeping its memory over a restart.</summary>
public abstract class FloorStrategy<TConfig> : Strategy<TConfig>
    where TConfig : StrategyConfig
{
    private const string _memory = "memory";

    /// <param name="config">The settings of the strategy.</param>
    /// <param name="markets">After a restart the Engine gives a position that only the venue remembers to the strategy that claims its market, and open orders too.</param>
    protected FloorStrategy(TConfig config, params MarketKey[] markets)
        : base(config with { ExternalOrderClaims = markets })
    {
    }

    protected override void OnOrderRejected(OrderRejected e) => Log.LogError("order {Order} was rejected: {Reason}", e.ClientOrderId, e.Reason);

    protected override void OnOrderDenied(OrderDenied e) => Log.LogError("order {Order} was denied: {Reason}", e.ClientOrderId, e.Reason);

    protected static IDictionary<string, byte[]> ToState<T>(T memory) =>
        new Dictionary<string, byte[]>(StringComparer.Ordinal) { [_memory] = JsonSerializer.SerializeToUtf8Bytes(memory, BytexJson.Options) };

    protected static T? FromState<T>(IDictionary<string, byte[]> state)
        where T : class => state.TryGetValue(_memory, out byte[]? json) ? JsonSerializer.Deserialize<T>(json, BytexJson.Options) : null;

    /// <summary>
    /// The Engine carries an unfinished order on by itself, so a check that waits for it never acts on half a trade. On a margin account
    /// a forced close is an order too: nothing gets in the way of it, and afterwards nothing is held, so nothing is ordered.
    /// </summary>
    protected bool IsAnOrderWorking() => Cache.OrdersOpen(strategyId: StrategyId).Count > 0 || Cache.OrdersInflight(strategyId: StrategyId).Count > 0;

    protected void Send(Instrument instrument, OrderSide side, decimal quantity, bool reduceOnly = false)
    {
        if (quantity > 0m)
        {
            SubmitOrder(OrderFactory.Market(instrument.Id, side, instrument.MakeQuantity(quantity), reduceOnly: reduceOnly));
        }
    }
}
