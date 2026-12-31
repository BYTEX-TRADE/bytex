using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

public sealed class ExitPairListTests
{
    [Theory]
    [InlineData(OrderSide.Buy, ContingencyType.Oco, TradingState.Active)]
    [InlineData(OrderSide.Buy, ContingencyType.Ouo, TradingState.Active)]
    [InlineData(OrderSide.Buy, ContingencyType.Oco, TradingState.Reducing)]
    [InlineData(OrderSide.Sell, ContingencyType.Oco, TradingState.Active)]
    public void A_reduce_only_stop_and_target_pair_shares_the_one_position_it_protects(
        OrderSide opened, ContingencyType contingency, TradingState state)
    {
        RiskHarness risk = Harness(opened);
        risk.Engine.SetTradingState(state);

        risk.SubmitList(Pair(opened, contingency, "1.000"));

        Assert.Empty(risk.Denied);
        Assert.Single(risk.Forwarded);
    }

    [Fact]
    public void Unlinked_reduce_only_orders_still_cannot_claim_the_position_twice()
    {
        RiskHarness risk = Harness(OrderSide.Buy);

        risk.SubmitList(
            TestOrders.Limit("first", Perp, OrderSide.Sell, "1.000", "110.0", reduceOnly: true),
            TestOrders.Limit("second", Perp, OrderSide.Sell, "1.000", "120.0", reduceOnly: true));

        Assert.Empty(risk.Forwarded);
        Assert.All(risk.Denied, denial => Assert.Equal("LIST_REDUCTION_EXCEEDS_POSITION", denial.Reason));
        Assert.Equal(2, risk.Denied.Count);
    }

    [Fact]
    public void A_pair_of_unequal_sizes_claims_only_its_larger_leg()
    {
        RiskHarness risk = Harness(OrderSide.Buy);
        Order[] pair = Pair(OrderSide.Buy, ContingencyType.Oco, "1.000", "0.500");

        risk.SubmitList(pair);

        Assert.Empty(risk.Denied);
        Assert.Single(risk.Forwarded);
    }

    [Fact]
    public void An_independent_reduction_beside_a_pair_still_cannot_claim_the_position_again()
    {
        RiskHarness risk = Harness(OrderSide.Buy);

        risk.SubmitList([.. Pair(OrderSide.Buy, ContingencyType.Oco, "1.000"),
            TestOrders.Limit("extra", Perp, OrderSide.Sell, "0.500", "120.0", reduceOnly: true)]);

        Assert.Empty(risk.Forwarded);
        Assert.Equal(3, risk.Denied.Count);
    }

    private static MarketKey Perp => TestInstruments.BtcPerp().Id;

    private static RiskHarness Harness(OrderSide opened)
    {
        var instrument = TestInstruments.BtcPerp();
        var risk = new RiskHarness(new OrderPolicyConfig());
        risk.Cache.AddInstrument(instrument);
        risk.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(TestIds.BybitAccount, (Currencies.USDT, 1_000m, 0m))));
        risk.AddPosition(instrument, opened, "1.000", "100.0");
        return risk;
    }

    // Only one leg of the pair can ever close the position: filling one cancels or shrinks the other.
    private static Order[] Pair(OrderSide opened, ContingencyType contingency, string quantity, string? targetQuantity = null)
    {
        bool isLong = opened == OrderSide.Buy;
        OrderSide exit = isLong ? OrderSide.Sell : OrderSide.Buy;
        var list = new OrderListId("OL-1");
        OrderParams Leg(string id, string other, string size) => TestOrders.Params(id, Perp, exit, size, reduceOnly: true) with
        {
            Contingency = contingency,
            OrderListId = list,
            LinkedOrderIds = [new ClientOrderId(other)],
        };

        return
        [
            StopMarketOrder.Create(Leg("stop", "target", quantity), Price.Parse(isLong ? "90.0" : "110.0")),
            LimitOrder.Create(Leg("target", "stop", targetQuantity ?? quantity), Price.Parse(isLong ? "110.0" : "90.0")),
        ];
    }
}
