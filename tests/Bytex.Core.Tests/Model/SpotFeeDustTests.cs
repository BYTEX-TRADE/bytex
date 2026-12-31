using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Model;

// A spot venue takes a buy's fee out of the coins it delivers, so the holding can sit between two size steps. An order
// can only sell whole steps, so what a close leaves below one step is wallet dust and the position is over.
public sealed class SpotFeeDustTests
{
    [Fact]
    public void Selling_every_whole_step_of_a_fee_reduced_holding_closes_the_position()
    {
        Position position = Open("0.100", "0.0001");
        Assert.Equal(0.0999m, position.SignedQuantity);

        // 0.099 is the most an order can sell of 0.0999 at a 0.001 size step.
        Sell(position, "close", "0.099");

        Assert.True(position.IsClosed);
        Assert.Equal(0m, position.SignedQuantity);
        Assert.Equal(new ClientOrderId("close"), position.ClosingOrderId);
    }

    [Fact]
    public void A_close_that_leaves_a_whole_step_keeps_the_position_open()
    {
        Position position = Open("0.100", "0.0001");

        Sell(position, "part", "0.098");

        Assert.True(position.IsOpen);
        Assert.Equal(0.0019m, position.SignedQuantity);
    }

    [Fact]
    public void A_buy_smaller_than_a_step_after_its_fee_still_opens_a_position()
    {
        Position position = Open("0.001", "0.000001");

        Assert.True(position.IsOpen);
        Assert.Equal(0.000999m, position.SignedQuantity);
    }

    private static Position Open(string quantity, string fee) => new(TestInstruments.BtcUsdt(),
        TestEvents.Filled(TestOrders.Market("open", TestIds.BtcUsdt, OrderSide.Buy, quantity), "T-1", quantity, "100.00",
            commission: fee, currency: Currencies.BTC, positionId: new PositionId("P-1")));

    private static void Sell(Position position, string clientOrderId, string quantity) => position.Apply(
        TestEvents.Filled(TestOrders.Market(clientOrderId, TestIds.BtcUsdt, OrderSide.Sell, quantity), "T-" + clientOrderId, quantity, "110.00",
            positionId: position.Id));
}
