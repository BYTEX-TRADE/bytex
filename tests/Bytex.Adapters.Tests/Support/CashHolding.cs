using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Support;

/// <summary>A long spot holding in the cache, as a filled buy leaves it.</summary>
internal static class CashHolding
{
    public static Position Open(TestTradingRuntime runtime, Instrument instrument, AccountId account, StrategyId strategy, decimal quantity)
    {
        var fill = new OrderFilled(runtime.Services.ModuleHostId, strategy, instrument.Id, new ClientOrderId("cash-entry"),
            new VenueOrderId("1"), account, new TradeId("cash-entry-1"), new PositionId("cash-holding"), OrderSide.Buy, OrderType.Market,
            instrument.MakeQuantity(quantity), instrument.MakePrice(100m), instrument.QuoteCurrency,
            Money.Zero(instrument.QuoteCurrency), LiquiditySide.Taker, Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now);
        var position = new Position(instrument, fill);
        runtime.TradingRuntime.Cache.AddPosition(position);
        return position;
    }
}
