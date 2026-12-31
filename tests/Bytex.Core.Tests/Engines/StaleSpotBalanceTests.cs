using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// A live venue reports a fill and the balance it changed as separate messages, and the fill often comes first. A balance
// recorded before the fill cannot say what the fill left in the wallet, so it must not size the exit of that fill.
public sealed class StaleSpotBalanceTests
{
    private static readonly UnixNanos Bought = TestOrders.T0 + TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(TradingState.Active, true, false)]
    [InlineData(TradingState.Reducing, true, false)]
    [InlineData(TradingState.Active, false, false)]
    [InlineData(TradingState.Reducing, false, false)]
    [InlineData(TradingState.Active, false, true)]
    public void An_exit_sent_before_the_balance_catches_up_keeps_the_size_of_the_position(TradingState state, bool reduceOnly, bool priced)
    {
        // The wallet held a little BTC before the buy; the balance with the bought coins has not arrived yet.
        RiskHarness risk = Harness(btc: 0.005m, reportedAt: TestOrders.T0);
        risk.Engine.SetTradingState(state);
        if (priced)
        {
            risk.Cache.AddTradeTick(new TradeTick(TestIds.BtcUsdt, Price.Parse("100.00"), Quantity.Parse("1.000"),
                AggressorSide.Buyer, new TradeId("P-1"), Bought, Bought));
        }

        risk.Submit(TestOrders.Market("exit", TestIds.BtcUsdt, OrderSide.Sell, "1.000", reduceOnly: reduceOnly));

        Assert.Empty(risk.Denied);
        Assert.Equal(1m, Assert.IsType<SubmitOrder>(Assert.Single(risk.Forwarded)).Order.Quantity.Value);
    }

    [Fact]
    public void A_balance_reported_after_the_fill_still_caps_the_exit()
    {
        RiskHarness risk = Harness(btc: 0.800m, reportedAt: Bought + TimeSpan.FromMilliseconds(1));

        risk.Submit(TestOrders.Market("exit", TestIds.BtcUsdt, OrderSide.Sell, "1.000", reduceOnly: true));

        Assert.Equal(0.800m, Assert.IsType<SubmitOrder>(Assert.Single(risk.Forwarded)).Order.Quantity.Value);
    }

    private static RiskHarness Harness(decimal btc, UnixNanos reportedAt)
    {
        var risk = new RiskHarness(new OrderPolicyConfig(), now: Bought);
        var instrument = TestInstruments.BtcUsdt();
        risk.Cache.AddInstrument(instrument);
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.BTC, btc, 0m), (Currencies.USDT, 1_000m, 0m))
            with { EventTime = reportedAt }));
        var buy = TestOrders.Market("entry", instrument.Id, OrderSide.Buy, "1.000");
        risk.Cache.AddPosition(new Position(instrument, TestEvents.Filled(buy, "T-1", "1.000", "100.00", positionId: new PositionId("P-1"), ts: Bought)));
        return risk;
    }
}
