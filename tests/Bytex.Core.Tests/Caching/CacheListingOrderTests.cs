using System.Globalization;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Caching;

// Why: a strategy places a whole ladder on one bar, so every rung carries the same timestamp. The cache lists orders
// and positions oldest first, and reports, exports and strategies read them in that order. Between equal timestamps
// the only oldest-first there is is the order in which they arrived.
public sealed class CacheListingOrderTests
{
    // More than the 16 elements up to which the sort of the base library happens to keep ties in place.
    private const int Many = 40;

    [Fact]
    public void Orders_created_at_one_instant_are_listed_in_the_order_they_were_added()
    {
        Cache cache = new();
        string[] submitted = [.. Enumerable.Range(1, Many).Select(Id)];
        foreach (string id in submitted)
        {
            cache.AddOrder(TestOrders.Limit(id, TestIds.BtcUsdt, OrderSide.Buy, "1", "100.00"));
        }

        Assert.Equal(submitted, cache.Orders().Select(o => o.ClientOrderId.Value));
        Assert.Equal(submitted, cache.Orders(marketKey: TestIds.BtcUsdt, side: OrderSide.Buy).Select(o => o.ClientOrderId.Value));
    }

    [Fact]
    public void A_working_order_that_took_the_place_of_a_closed_one_is_still_listed_last()
    {
        Cache cache = new();
        List<LimitOrder> working = [];
        foreach (int i in Enumerable.Range(1, 3))
        {
            working.Add(Accept(cache, Id(i)));
        }

        working[0].Apply(TestEvents.Filled(working[0], "T-1", "1", "100.00"));
        cache.UpdateOrder(working[0]);
        Accept(cache, Id(4));

        Assert.Equal([Id(2), Id(3), Id(4)], cache.OrdersOpen().Select(o => o.ClientOrderId.Value));
    }

    [Fact]
    public void Time_still_comes_before_arrival()
    {
        Cache cache = new();
        cache.AddOrder(TestOrders.Limit("LATE", TestIds.BtcUsdt, OrderSide.Buy, "1", "100.00", createdTime: UnixNanos.FromSeconds(20)));
        cache.AddOrder(TestOrders.Limit("EARLY", TestIds.BtcUsdt, OrderSide.Buy, "1", "100.00", createdTime: UnixNanos.FromSeconds(10)));

        Assert.Equal(["EARLY", "LATE"], cache.Orders().Select(o => o.ClientOrderId.Value));
    }

    [Fact]
    public void Positions_opened_at_one_instant_are_listed_in_the_order_they_were_opened()
    {
        Cache cache = new();
        string[] opened = [.. Enumerable.Range(1, Many).Select(i => "P" + Id(i))];
        foreach (string id in opened)
        {
            MarketOrder order = TestOrders.Market("O" + id, TestIds.BtcUsdt, OrderSide.Buy, "1");
            cache.AddPosition(new Position(TestInstruments.BtcUsdt(), TestEvents.Filled(order, "T" + id, "1", "100.00", positionId: new(id))));
        }

        Assert.Equal(opened, cache.Positions().Select(p => p.Id.Value));
        Assert.Equal(opened, cache.PositionsOpen().Select(p => p.Id.Value));
    }

    private static string Id(int i) => "-" + i.ToString("00", CultureInfo.InvariantCulture);

    private static LimitOrder Accept(Cache cache, string id)
    {
        LimitOrder order = TestOrders.Limit(id, TestIds.BtcUsdt, OrderSide.Buy, "1", "100.00");
        cache.AddOrder(order);
        order.Apply(TestEvents.Submitted(order));
        order.Apply(TestEvents.Accepted(order, "V" + id));
        cache.UpdateOrder(order);
        return order;
    }
}
