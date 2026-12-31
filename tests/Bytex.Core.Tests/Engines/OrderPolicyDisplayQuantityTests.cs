using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: the display quantity is the visible slice of an iceberg. A slice of zero, larger than
// the order, or off the instrument's size grid is not an iceberg the venue can hold; the
// pre-trade check that judges quantity and price must judge it too.
public class OrderPolicyDisplayQuantityTests
{
    private static RiskHarness Harness()
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        return h;
    }

    private static LimitOrder Iceberg(string quantity, string display) => LimitOrder.Create(
        TestOrders.Params("O-1", TestIds.BtcUsdt, OrderSide.Buy, quantity),
        Price.Parse("50000.00"),
        displayQuantity: Quantity.Parse(display));

    [Theory]
    [InlineData("0.000", "DISPLAY_QUANTITY_ZERO")]
    [InlineData("1.001", "DISPLAY_QUANTITY_EXCEEDS_QUANTITY")]
    [InlineData("0.0001", "DISPLAY_QUANTITY_PRECISION")]
    public void An_impossible_display_quantity_is_denied(string display, string reason)
    {
        RiskHarness h = Harness();

        h.Submit(Iceberg("1.000", display));

        Assert.Empty(h.Forwarded);
        Assert.StartsWith(reason, Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_display_quantity_off_the_size_increment_is_denied()
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(sizeIncrement: 0.010m));

        h.Submit(Iceberg("1.000", "0.005"));

        Assert.Empty(h.Forwarded);
        Assert.StartsWith("DISPLAY_QUANTITY_INCREMENT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.100")]
    [InlineData("1.000")]
    public void A_display_quantity_within_the_order_is_forwarded(string display)
    {
        RiskHarness h = Harness();

        var command = h.Submit(Iceberg("1.000", display));

        Assert.Same(command, Assert.Single(h.Forwarded));
        Assert.Empty(h.Denied);
    }
}
