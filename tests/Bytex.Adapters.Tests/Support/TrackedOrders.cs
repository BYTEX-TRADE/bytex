using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Support;

internal static class TrackedOrders
{
    internal static void Accept(Order order, AccountId account, string id)
    {
        order.Apply(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, account, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
        order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, new VenueOrderId(id), account, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
    }

    internal static void PartFill(Order order, AccountId account, Instrument instrument, decimal quantity)
    {
        Accept(order, account, "28");
        order.Apply(new OrderFilled(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            order.VenueOrderId, account, new TradeId("trade-1"), null, order.Side, order.Type,
            instrument.MakeQuantity(quantity), order.Price!.Value, instrument.QuoteCurrency,
            new Money(0m, instrument.QuoteCurrency), LiquiditySide.Maker, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
    }

    internal static void Release(Order order, Price price) =>
        order.Apply(new OrderReleased(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, price, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
}
