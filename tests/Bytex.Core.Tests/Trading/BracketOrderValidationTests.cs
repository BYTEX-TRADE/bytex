using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Trading;

// Why: a bracket's exits inherit the entry quantity. When that quantity is denominated in
// quote currency, the same number converts to more base at the stop than the entry opened
// and less at the target; and a stop on the far side of the target is not protection.
public class BracketOrderValidationTests
{
    private static OrderFactory NewFactory() =>
        new(new ModuleHostId("TESTER-001"), new StrategyId("EMACross-007"),
            new TestClock(UnixNanos.Parse("2024-01-01T00:00:00Z")));

    [Fact]
    public void A_quote_sized_bracket_is_refused()
    {
        OrderFactory factory = NewFactory();

        Assert.Throws<ArgumentException>(() => factory.BracketOrder(
            TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1000.000"),
            Price.Parse("45000.00"), Price.Parse("55000.00"), quoteQuantity: true));
        Assert.Equal(0, factory.OrderIdCount);
        Assert.Equal(0, factory.ListIdCount);
    }

    [Theory]
    [InlineData(OrderSide.Buy, "55000.00", "45000.00")]
    [InlineData(OrderSide.Buy, "50000.00", "50000.00")]
    [InlineData(OrderSide.Sell, "45000.00", "55000.00")]
    [InlineData(OrderSide.Sell, "50000.00", "50000.00")]
    public void A_stop_not_behind_the_target_is_refused(OrderSide side, string stop, string target)
    {
        OrderFactory factory = NewFactory();

        Assert.Throws<ArgumentException>(() => factory.BracketOrder(
            TestIds.BtcUsdt, side, Quantity.Parse("1.000"), Price.Parse(stop), Price.Parse(target)));
        Assert.Equal(0, factory.OrderIdCount);
        Assert.Equal(0, factory.ListIdCount);
    }

    [Theory]
    [InlineData(OrderSide.Buy, "45000.00", "55000.00")]
    [InlineData(OrderSide.Sell, "55000.00", "45000.00")]
    public void A_bracket_with_the_stop_behind_the_target_is_built(OrderSide side, string stop, string target)
    {
        var list = NewFactory().BracketOrder(
            TestIds.BtcUsdt, side, Quantity.Parse("1.000"), Price.Parse(stop), Price.Parse(target));

        Assert.Equal(3, list.Orders.Count);
    }
}
