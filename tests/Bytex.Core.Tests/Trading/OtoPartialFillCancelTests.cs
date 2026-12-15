using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Trading;

// Why: with ManageContingentOrders an OTO parent that dies takes its children with it - but only a parent that
// never filled. Once part of the entry has filled, the released exits are what protect that part of the position;
// cancelling the rest of the entry must not cancel them too.
public class OtoPartialFillCancelTests
{
    private static StrategyConfig Managing() => new() { StrategyId = TestIds.Strategy, ManageContingentOrders = true };

    private static (TradingRuntimeHarness H, OrderList Bracket) PartlyFilledBracket()
    {
        TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy(Managing());
        OrderList bracket = strategy.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("45000.00"), Price.Parse("55000.00"),
            entryPrice: Price.Parse("50000.00"), entryType: OrderType.Limit);
        strategy.DoSubmitList(bracket);
        h.Accept(bracket.First);

        // 0.400 of the entry fills: the exits are released and go to the venue to protect it.
        h.Client.EmitFilled(bracket.First, "T-1", "0.400", "50000.00");
        h.Accept(bracket.Orders[1]);
        h.Accept(bracket.Orders[2]);
        h.Client.Commands.Clear();
        return (h, bracket);
    }

    [Fact(Skip = "BUG: #845 - cancelling a partly filled OTO entry cancels the exits protecting the filled part")]
    public void Cancelling_the_rest_of_a_partly_filled_entry_keeps_its_exits()
    {
        (TradingRuntimeHarness h, OrderList bracket) = PartlyFilledBracket();
        using TradingRuntimeHarness _ = h;

        h.Client.EmitCanceled(bracket.First);

        Assert.Equal(1, h.Cache.PositionsOpenCount());
        Assert.Empty(h.Client.Received<CancelOrder>());
        Assert.True(h.Cache.Order(bracket.Orders[1].ClientOrderId)!.IsOpen);
        Assert.True(h.Cache.Order(bracket.Orders[2].ClientOrderId)!.IsOpen);
    }

    [Fact(Skip = "BUG: #845 - cancelling a partly filled OTO entry cancels the exits protecting the filled part")]
    public void Expiry_of_the_rest_of_a_partly_filled_entry_keeps_its_exits()
    {
        (TradingRuntimeHarness h, OrderList bracket) = PartlyFilledBracket();
        using TradingRuntimeHarness _ = h;

        h.Client.EmitExpired(bracket.First);

        Assert.Empty(h.Client.Received<CancelOrder>());
    }
}
