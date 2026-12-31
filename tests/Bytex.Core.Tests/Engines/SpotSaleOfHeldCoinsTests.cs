using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Selling coins the wallet already holds books a short position. That position counts what has been sold, not what is
// left to sell, so a further sale must not be cut down to it.
public sealed class SpotSaleOfHeldCoinsTests
{
    [Theory]
    [InlineData(TradingState.Active)]
    [InlineData(TradingState.Reducing)]
    public void A_second_sale_of_held_coins_is_not_cut_to_the_size_of_the_first(TradingState state)
    {
        RiskHarness risk = Harness(btc: 9m);
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Sell, "1.000", "100.00");
        risk.Engine.SetTradingState(state);

        risk.Submit(TestOrders.Market("next-sale", TestIds.BtcUsdt, OrderSide.Sell, "5.000"));

        Assert.Empty(risk.Denied);
        Assert.Equal(5m, Assert.IsType<SubmitOrder>(Assert.Single(risk.Forwarded)).Order.Quantity.Value);
    }

    [Fact]
    public void A_sale_of_more_than_the_wallet_holds_is_still_cut_to_the_wallet()
    {
        RiskHarness risk = Harness(btc: 4m);
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "6.000", "100.00");
        risk.Engine.SetTradingState(TradingState.Reducing);

        risk.Submit(TestOrders.Market("close", TestIds.BtcUsdt, OrderSide.Sell, "5.000"));

        Assert.Equal(4m, Assert.IsType<SubmitOrder>(Assert.Single(risk.Forwarded)).Order.Quantity.Value);
    }

    [Fact]
    public void A_further_sale_of_more_than_is_left_is_cut_to_what_is_left()
    {
        RiskHarness risk = Harness(btc: 4m);
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Sell, "1.000", "100.00");
        risk.Engine.SetTradingState(TradingState.Reducing);

        risk.Submit(TestOrders.Market("rest", TestIds.BtcUsdt, OrderSide.Sell, "5.000"));

        Assert.Equal(4m, Assert.IsType<SubmitOrder>(Assert.Single(risk.Forwarded)).Order.Quantity.Value);
    }

    private static RiskHarness Harness(decimal btc)
    {
        var risk = new RiskHarness(new OrderPolicyConfig());
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt());
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.BTC, btc, 0m), (Currencies.USDT, 1_000m, 0m))));
        return risk;
    }
}
