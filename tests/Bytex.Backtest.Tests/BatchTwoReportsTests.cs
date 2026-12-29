using System.Reflection;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Bytex.Backtest.Tests;

public sealed class BatchTwoReportsTests
{
    private static TwapSchedule AddTwap(SimHarness sim)
    {
        var schedule = new TwapSchedule(new TwapScheduleConfig { OrderScheduleId = new OrderScheduleId("TWAP"),
            Horizon = TimeSpan.FromMilliseconds(300), Interval = TimeSpan.FromMilliseconds(100) });
        sim.Engine.AddOrderSchedule(schedule);
        return schedule;
    }

    [Fact]
    public void Issue3981_MalformedOptionalDurationsCancelOnlyTheInvalidInstructions()
    {
        using var sim = SimHarness.Perp();
        var algo = AddTwap(sim);
        var invalid = new List<Order>();
        Order? valid = null;
        sim.Quote(100, 100, 100).At(150, s =>
        {
            foreach (var key in new[] { "horizon", "interval" })
            {
                invalid.Add(s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(3), orderScheduleId: algo.OrderScheduleId,
                    orderScheduleParams: new Dictionary<string, string> { [key] = "later" })));
            }
            valid = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(3), orderScheduleId: algo.OrderScheduleId));
        }).Quote(500, 101, 101).Run();
        Assert.All(invalid, order =>
        {
            Assert.True(order.IsClosed);
            Assert.Empty(sim.Engine.Cache.OrdersForExecSpawn(order.ClientOrderId));
        });
        Assert.Equal(3, sim.Engine.Cache.OrdersForExecSpawn(valid!.ClientOrderId).Count);
    }

    [Fact]
    public void Issue5814_HedgedSlicesShareOnePositionWhenParentHadNoExplicitIdentity()
    {
        using var sim = SimHarness.Perp(new SimOptions { OmsType = OmsType.Hedging });
        var algo = AddTwap(sim);
        Order? parent = null;
        sim.Quote(100, 100, 100).At(150, s => parent = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(3),
            orderScheduleId: algo.OrderScheduleId))).Quote(500, 100, 100).Run();
        var position = Assert.Single(sim.Engine.Cache.PositionsOpen());
        Assert.Equal(3m, position.SignedQuantity);
        Assert.Equal(position.Id, sim.Engine.Cache.PositionIdFor(parent!.ClientOrderId));
        Assert.All(sim.Engine.Cache.OrdersForExecSpawn(parent.ClientOrderId), o => Assert.Equal(position.Id, o.PositionId));
    }

    [Fact]
    public void Issue5968_InverseQuoteBudgetBuysEveryAffordableWholeContractAcrossSlices()
    {
        var spec = new InstrumentSpec
        {
            Id = TestInstruments.InversePerp().Id, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD, IsInverse = true,
            Multiplier = new Quantity(10m, 0), PricePrecision = 1, PriceIncrement = new Price(.5m, 1),
            SizePrecision = 0, SizeIncrement = new Quantity(1m, 0),
        };
        using var sim = SimHarness.For(new CryptoPerpetual(spec), new SimOptions { AccountType = AccountType.Margin,
            StartingBalances = [new Money(100m, Currencies.BTC)], BypassRisk = true });
        var algo = AddTwap(sim);
        Order? parent = null;
        sim.Quote(100, 1000, 1000).At(150, s => parent = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(103),
            quoteQuantity: true, orderScheduleId: algo.OrderScheduleId))).Quote(500, 1000, 1000).Run();
        var slices = sim.Engine.Cache.OrdersForExecSpawn(parent!.ClientOrderId);
        Assert.Equal(3, slices.Count);
        Assert.Equal(10m, slices.Sum(o => o.FilledQuantity.Value));
        Assert.Equal(103m, slices.Sum(o => o.InitEvent.Quantity.Value));
    }

    [Fact]
    public void Issue6005_StoppingAndRestartingTwapLeavesNoUntrackedInstruction()
    {
        using var sim = SimHarness.Perp();
        var algo = AddTwap(sim);
        Order? parent = null;
        sim.Quote(100, 100, 100).At(150, s => parent = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(6),
            orderScheduleId: algo.OrderScheduleId))).At(175, _ => { algo.Stop(); algo.Start(); }).Quote(500, 100, 100).Run();
        Assert.Equal(OrderStatus.Canceled, parent!.Status);
        Assert.Empty(algo.Working);
        Assert.Single(sim.Engine.Cache.OrdersForExecSpawn(parent.ClientOrderId));
    }

    [Fact]
    public void Issue3670_ParentNotionalAndCommissionIncludeExecutedChildren()
    {
        using var sim = SimHarness.Perp(new SimOptions { FeeModel = new FixedFeeModel(new Money(1, Currencies.USDT)) });
        var algo = AddTwap(sim);
        Order? parent = null;
        sim.Quote(100, 100, 100).At(150, s => parent = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(3),
            orderScheduleId: algo.OrderScheduleId))).Quote(200, 105, 105).Quote(450, 105, 105).Run();
        var row = Assert.Single(sim.Engine.GetResult().Orders, o => o.ClientOrderId == parent!.ClientOrderId);
        Assert.Equal(310m, row.ExecutedQuoteNotional!.Value.Amount);
        Assert.Equal(3m, row.QuoteCommission!.Value.Amount);
    }

    [Fact]
    public void Issue3520_ReferencePriceDoesNotMultiplyAnExistingQuoteBudget()
    {
        using var sim = SimHarness.Spot();
        var factory = sim.Strategy.Orders;
        var quote = factory.Market(sim.Id, OrderSide.Buy, sim.Qty(100), quoteQuantity: true);
        var basis = factory.Market(sim.Id, OrderSide.Buy, sim.Qty(2));
        foreach (var order in new[] { quote, basis })
        {
            var valued = new MarketOrder(order.InitEvent with { SizingReferencePrice = 50 });
            Assert.Equal(100m, OrderReportRow.From(valued, sim.Instrument).EstimatedQuoteNotional!.Value.Amount);
        }
    }

    [Fact]
    public void Issue3954_PositionClosedByReleasedStopKeepsItsProtectiveExitReason()
    {
        using var sim = SimHarness.Perp();
        sim.Quote(100, 100, 101).At(150, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1))))
            .At(160, s => s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(1), sim.Px(95),
                reduceOnly: true, emulationTrigger: TriggerType.BidAsk))).Quote(250, 90, 91).Run();
        Assert.Equal("stop", Assert.Single(sim.Engine.GetResult().Positions).ExitReason);
    }

    [Fact]
    public void Issue4131_EquityStatisticsIncludeFlatInterveningUtcDays()
    {
        using var sim = StatisticsScenario.Run(dayA: 0, dayB: 2, dayC: 3, dayD: 4);
        var stats = Assert.Single(sim.Engine.GetResult().Currencies, c => c.Currency == Currencies.USDT);
        StatisticsScenario.AssertDailyRatios(stats, [9d / 1_000_000, 0, -8d / 1_000_009, 2d / 1_000_001, 1d / 1_000_003]);
        var first = UnixNanos.FromSeconds(1_700_000_000);
        EquityPoint[] samples = [new(first, 120), new(first + TimeSpan.FromDays(2), 132)];
        var method = typeof(BacktestResult).GetMethod("DailyReturns", BindingFlags.Static | BindingFlags.NonPublic)!;
        var changes = (List<double>)method.Invoke(null, [samples, 100m])!;
        Assert.Equal(new[] { .2, 0, .1 }, changes);
    }

    [Fact]
    public void Issue4373_AdvanceDrainsATimerCreatedByAnEndpointVenueCommand()
    {
        var latency = new LatencyModel(TimeSpan.Zero, TimeSpan.FromMilliseconds(100), TimeSpan.Zero, TimeSpan.Zero);
        using var sim = SimHarness.Spot(new SimOptions { LatencyModel = latency });
        var clock = sim.Engine.TradingRuntime.Clock;
        UnixNanos? fired = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe(Topics.AllOrderEvents, message =>
        {
            if (message is OrderAccepted) { clock.SetTimeAlert("after-accept", clock.Timestamp, _ => fired = clock.Timestamp); }
        });
        sim.Quote(100, 99, 101).At(200, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(90))));
        sim.Engine.Run(end: Scripted.Ms(300), streaming: true);
        Assert.Equal(Scripted.Ms(300), fired);
    }

    [Fact]
    public void Issue4766_EndWithPaperCloseFlattensExternalAndCancelsLocalHeldOrders()
    {
        using var sim = SimHarness.Perp(new SimOptions { BypassRisk = true });
        var runtime = sim.Engine.TradingRuntime;
        var external = new OrderFactory(runtime.ModuleHostId, StrategyId.External, runtime.Clock);
        Order? held = null;
        sim.Quote(100, 99, 101).At(200, s =>
        {
            var entry = external.Market(sim.Id, OrderSide.Buy, sim.Qty(1));
            runtime.MessageBus.Send(Endpoints.OrderPolicyExecute, new SubmitOrder(runtime.ModuleHostId, StrategyId.External,
                entry, null, null, null, Guid.NewGuid(), s.Now));
            held = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1), sim.Px(110), emulationTrigger: TriggerType.BidAsk));
        }).Quote(300, 99, 101);
        sim.Engine.Run(streaming: true);
        Assert.Equal(StrategyId.External, Assert.Single(sim.Engine.Cache.PositionsOpen()).StrategyId);
        Assert.True(held!.IsEmulated);
        sim.Engine.EndWithPaperClose();
        Assert.Empty(sim.Engine.Cache.PositionsOpen());
        Assert.Equal(OrderStatus.Canceled, held.Status);
    }

    private sealed class Monitor : RuntimeModule { }

    [Fact]
    public void Issue5830_StoppedResultsIdentifyTheFaultedModuleOrSchedule()
    {
        foreach (bool schedule in new[] { false, true })
        {
            using var engine = new BacktestEngine(new BacktestEngineConfig { StopOnRuntimeModuleFault = true });
            var instrument = TestInstruments.Spot();
            engine.AddInstrument(instrument);
            engine.AddVenue(new SimulatedVenueConfig { Venue = instrument.Venue, StartingBalances = [new Money(10000, Currencies.USDT)] });
            var healthy = new ScriptedStrategy(new ScriptedStrategyConfig());
            engine.AddStrategy(healthy);
            RuntimeModule component;
            if (schedule)
            {
                var twap = new TwapSchedule(new TwapScheduleConfig { OrderScheduleId = new OrderScheduleId("Pacing") });
                engine.AddOrderSchedule(twap);
                component = twap;
            }
            else
            {
                component = new Monitor();
                engine.AddRuntimeModule(component);
            }
            engine.HistoricalDispatch = _ => component.Fault();
            engine.AddData([Scripted.Quote(instrument, 100, 99, 101), Scripted.Quote(instrument, 200, 99, 101)]);
            engine.Run();
            var result = engine.GetResult();
            Assert.Empty(result.FaultedStrategies);
            Assert.False(healthy.IsFaulted);
            Assert.Equal(1, result.Iterations);
            Assert.Contains(component.Id.Value, result.Summary());
            Assert.Contains("Stopped.", TearsheetWriter.ToHtml(result));
            Assert.Contains(component.Id.Value, TearsheetWriter.ToHtml(result));
        }
    }
}
