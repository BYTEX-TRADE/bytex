using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: a netting order that closes a position and opens the next one belongs to the position it opened. A single
// fill that flips already says so (the flip test in OrderCoordinatorPositionTests); the same order filling in two
// trades - one that takes the position to flat and one that opens the opposite side - has to end in the same place.
public class NettingReopenAcrossFillsTests
{
    private static PositionId FirstNettingId => new("bx-market:v2/BINANCE/BTCUSDT-S-001");

    private static PositionId SecondNettingId => new("bx-market:v2/BINANCE/BTCUSDT-S-001-2");

    [Fact(Skip = "BUG: #846 - a netting order that closes then reopens across two fills keeps the closed position id")]
    public void Order_that_goes_flat_and_then_opens_the_other_side_points_at_the_position_it_opened()
    {
        ExecHarness h = new();
        h.FillMarket("O-1", OrderSide.Buy, "1.000", "50000.00");
        MarketOrder selling = h.SubmitAndAccept(TestOrders.Market("O-2", TestIds.BtcUsdt, OrderSide.Sell, "1.500"));

        // First trade takes the long to exactly flat, the second opens a short of the rest.
        h.Engine.Process(TestEvents.Filled(selling, "T-2", "1.000", "52000.00"));
        h.Engine.Process(TestEvents.Filled(selling, "T-3", "0.500", "52000.00"));

        Position closed = Assert.Single(h.Cache.PositionsClosed());
        Position opened = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal(FirstNettingId, closed.Id);
        Assert.Equal(SecondNettingId, opened.Id);
        Assert.Equal(PositionSide.Short, opened.Side);

        Assert.Equal(OrderStatus.Filled, selling.Status);
        Assert.Equal(SecondNettingId, selling.PositionId);
        Assert.Same(opened, h.Cache.PositionForOrder(selling.ClientOrderId));
        Assert.Equal(SecondNettingId, h.Cache.PositionIdFor(selling.ClientOrderId));
    }
}
