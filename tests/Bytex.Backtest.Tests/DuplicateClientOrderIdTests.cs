using Bytex.Backtest.Tests.Support;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;

namespace Bytex.Backtest.Tests;

// Why: a reservation is the only thing stopping one balance backing two orders in the simulator, and every
// order event is routed by client order id. A second order submitted under an id already in use therefore
// threatened the first twice over: its rejection landed on the original, and the simulator deregistered and
// released the original's hold while it was still resting.
public sealed class DuplicateClientOrderIdTests
{
    private static SimOptions Cash(decimal usdt) => new()
    {
        StartingBalances = [new Money(usdt, Currencies.USDT)],
        FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        BypassRisk = true,
    };

    [Fact]
    public void A_duplicate_client_order_id_does_not_release_the_original_reservation()
    {
        // Resting buy 10 @ 10 holds the whole 100. A duplicate under the same client order id is refused before
        // it is sent - events route by id, so its rejection would otherwise land on the original - and the
        // original keeps its hold: a further buy of 9.5 @ 10 still finds nothing free, and the original can
        // still be cancelled by its id.
        using SimHarness sim = SimHarness.Spot(Cash(100m));
        LimitOrder? original = null;
        LimitOrder? duplicate = null;
        LimitOrder? third = null;
        sim.Quote(1000, 9.90m, 10.10m, size: 10m)
            .At(1500, s => original = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(10.00m), clientOrderId: new ClientOrderId("dup-1"))))
            .At(2000, s => duplicate = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(10.00m), clientOrderId: new ClientOrderId("dup-1"))))
            .At(2500, s => third = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9.5m), sim.Px(10.00m))))
            .At(3000, s => s.Cancel(original!))
            .Quote(3500, 9.90m, 10.10m, size: 10m)
            .Run();

        Assert.Equal(OrderStatus.Initialized, duplicate!.Status);
        Assert.Equal(OrderStatus.Rejected, third!.Status);
        Assert.Equal(OrderStatus.Canceled, original!.Status);
        Assert.Equal(100m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Duplicate_ids_inside_one_list_across_instruments_are_refused_before_either_leg_rests()
    {
        // The matching engines detect duplicate ids per instrument, so two legs of one list on different
        // instruments under the same client order id would both be accepted - and the second leg's reservation,
        // keyed by that id, would release the first leg's hold while it is still resting. The whole list is
        // refused before anything is sent, so neither leg rests and the balance stays untouched.
        CurrencyPair btc = TestInstruments.Spot(TestInstruments.Sim);
        CurrencyPair eth = TestInstruments.EthSpot(TestInstruments.Sim);
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "duplicate-list-ids",
            TradingRuntime = new TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = false,
                SaveState = false,
                OrderPolicy = new OrderPolicyConfig { Bypass = true },
            },
        });
        engine.AddInstrument(btc);
        engine.AddInstrument(eth);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestInstruments.Sim,
            StartingBalances = [new Money(100m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        });
        ScriptedStrategy strategy = new(new ScriptedStrategyConfig
        {
            StrategyId = SimHarness.StrategyId,
            QuoteSubscriptions = [btc.Id, eth.Id],
        });
        engine.AddStrategy(strategy);
        engine.AddData([
            Scripted.Quote(btc, 1000, 9.90m, 10.10m, size: 10m),
            Scripted.Quote(eth, 1000, 9.90m, 10.10m, size: 10m),
            Scripted.Quote(btc, 3000, 9.90m, 10.10m, size: 10m),
        ]);
        LimitOrder? btcLeg = null;
        LimitOrder? ethLeg = null;
        strategy.At(Scripted.Ms(2000), s =>
        {
            btcLeg = s.Orders.Limit(btc.Id, OrderSide.Buy, btc.MakeQuantity(10m), btc.MakePrice(10.00m), clientOrderId: new ClientOrderId("dup-list"));
            ethLeg = s.Orders.Limit(eth.Id, OrderSide.Buy, eth.MakeQuantity(10m), eth.MakePrice(10.00m), clientOrderId: new ClientOrderId("dup-list"));
            s.SubmitList(new OrderList(s.Orders.GenerateOrderListId(), [btcLeg, ethLeg]));
        });

        engine.Run();

        Assert.Equal(OrderStatus.Initialized, btcLeg!.Status);
        Assert.Equal(OrderStatus.Initialized, ethLeg!.Status);
        Assert.Equal(0, engine.Exchanges[TestInstruments.Sim].OpenOrderCount);
        Assert.Equal(100m, engine.Exchanges[TestInstruments.Sim].Balances[Currencies.USDT]);
    }

    [Fact]
    public void A_refused_list_denies_its_clean_legs_instead_of_dropping_them_silently()
    {
        // One leg reuses a resting order's id, so the whole list is refused. The clean leg must hear
        // about it (Denied), the duplicate leg gets no event that could land on the original, and the
        // original keeps resting with its reservation.
        using SimHarness sim = SimHarness.Spot(Cash(100m));
        LimitOrder? original = null;
        LimitOrder? duplicate = null;
        LimitOrder? clean = null;
        sim.Quote(1000, 9.90m, 10.10m, size: 10m)
            .At(1500, s => original = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(10.00m), clientOrderId: new ClientOrderId("dup-2"))))
            .At(2000, s =>
            {
                duplicate = s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(10.00m), clientOrderId: new ClientOrderId("dup-2"));
                clean = s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(10.00m), clientOrderId: new ClientOrderId("clean-1"));
                s.SubmitList(new OrderList(s.Orders.GenerateOrderListId(), [duplicate, clean]));
            })
            .Quote(3000, 9.90m, 10.10m, size: 10m)
            .Run();

        Assert.Equal(OrderStatus.Denied, clean!.Status);
        Assert.Equal(OrderStatus.Initialized, duplicate!.Status);
        Assert.NotEqual(OrderStatus.Canceled, original!.Status);
        Assert.NotEqual(OrderStatus.Rejected, original.Status);
        Assert.Equal(100m, sim.Balance(Currencies.USDT));
    }
}
