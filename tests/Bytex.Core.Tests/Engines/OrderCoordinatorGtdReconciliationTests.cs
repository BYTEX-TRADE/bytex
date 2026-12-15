using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Binance futures ("GTD") and KuCoin ("GTT") report a good-till-date order's time in force as Gtd, but their order status
// reports carry no expire time. A resting GTD limit order the node does not know (placed elsewhere, or before a restart)
// must still be adopted, and it must not stop the rest of the venue's mass status from being reconciled.
public class OrderCoordinatorGtdReconciliationTests
{
    private static UnixNanos At(int seconds) => TestOrders.T0 + TimeSpan.FromSeconds(seconds);

    private static OrderStatusReport Report(string venueOrderId, TimeInForce tif, string price) => new(
        TestIds.BinanceAccount, TestIds.BtcUsdt, null, new VenueOrderId(venueOrderId), OrderSide.Buy, OrderType.Limit, tif, OrderStatus.Accepted,
        Quantity.Parse("1.000"), Quantity.Parse("0.000"), At(1), At(9), At(10), Guid.NewGuid(), Price: Price.Parse(price));

    [Fact(Skip = "BUG: #788 - a GTD report without an expire time aborts reconciliation")]
    public void A_resting_gtd_order_reported_without_an_expire_time_is_adopted_and_does_not_abort_reconciliation()
    {
        ExecHarness h = new();

        h.Engine.ReconcileMassStatus(new ExecutionMassStatus(
            h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance,
            [
                Report("V-GTD", TimeInForce.Gtd, "49000.00"),
                Report("V-GTC", TimeInForce.Gtc, "48000.00"),
            ],
            [],
            [],
            At(10), Guid.NewGuid()));

        Assert.NotNull(h.Cache.OrderForVenueId(new VenueOrderId("V-GTD")));
        Assert.NotNull(h.Cache.OrderForVenueId(new VenueOrderId("V-GTC")));
    }
}
