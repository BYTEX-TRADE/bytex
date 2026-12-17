using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Timing;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

// Why: a check against the venue that sees an order filled further than the node knows, but not the trade behind it
// (a venue whose fill list lags its order status, or a fill past the first page), books the difference as a fill of
// its own. When a later check brings the venue's real trade for that same quantity, it is the same fill, not a second
// one: the order and the position have to stay at what the venue says has filled.
public sealed class ReconciledFillTests
{
    private static readonly UnixNanos T0 = UnixNanos.FromSeconds(1_700_000_000);

    [Fact]
    public async Task A_trade_that_arrives_after_its_quantity_was_synthesised_is_not_booked_again()
    {
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Live }, new TestClock(T0));
        CurrencyPair btc = TestInstruments.BtcUsdt("FAKE");
        runtime.Cache.AddInstrument(btc);
        FakeExecutionClient exec = new(new ClientId("FAKE-EXEC"), new Venue("FAKE"), runtime.Services, new Journal());
        runtime.OrderCoordinator.RegisterClient(exec);
        ProbeStrategy strategy = new();
        runtime.ModuleHost.AddStrategy(strategy);
        runtime.Start();
        await exec.ConnectAsync(CancellationToken.None);

        LimitOrder order = strategy.Orders.Limit(btc.Id, OrderSide.Buy, btc.MakeQuantity(1m), btc.MakePrice(20_000m));
        strategy.Submit(order);
        Assert.Equal(OrderStatus.Accepted, order.Status);
        VenueOrderId venueId = order.VenueOrderId!.Value;

        OrderStatusReport report = new(exec.AccountId, btc.Id, order.ClientOrderId, venueId, OrderSide.Buy, OrderType.Limit, TimeInForce.Gtc, OrderStatus.PartiallyFilled,
            btc.MakeQuantity(1m), btc.MakeQuantity(0.4m), T0, T0, T0, Guid.NewGuid(), btc.MakePrice(20_000m), AvgPx: 20_000m);

        // First check: the venue says 0.4 has filled, and its fill list does not carry the trade yet.
        runtime.OrderCoordinator.ReconcileMassStatus(new ExecutionMassStatus(exec.ClientId, exec.AccountId, exec.Venue, [report], [], [], T0, Guid.NewGuid()));
        Assert.Equal(0.4m, order.FilledQuantity.Value);

        // Second check: still 0.4 filled, and now the one trade behind it is listed.
        FillReport trade = new(exec.AccountId, btc.Id, venueId, new TradeId("T-9"), OrderSide.Buy, btc.MakeQuantity(0.4m), btc.MakePrice(20_000m),
            Money.Zero(Currencies.USDT), LiquiditySide.Maker, T0, T0, Guid.NewGuid(), order.ClientOrderId);
        runtime.OrderCoordinator.ReconcileMassStatus(new ExecutionMassStatus(exec.ClientId, exec.AccountId, exec.Venue, [report], [trade], [], T0, Guid.NewGuid()));

        Assert.Equal(0.4m, order.FilledQuantity.Value);
        Assert.Equal(0.4m, Assert.Single(runtime.Cache.PositionsOpen()).Quantity.Value);
    }
}
