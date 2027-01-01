using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;

namespace Bytex.Core.Tests.Engines;

public sealed class BatchTwoLifecycleTests
{
    private static void Report(ExecHarness h, PositionId? id, decimal size, decimal cost)
    {
        var time = h.Clock.Timestamp + TimeSpan.FromSeconds(4);
        var position = new PositionStatusReport(TestIds.BinanceAccount, TestIds.BtcUsdt, PositionSide.Long,
            new Quantity(size, 3), time, time, Guid.NewGuid(), id, cost);
        h.Engine.ReconcileMassStatus(new ExecutionMassStatus(h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance,
            [], [], [position], time, Guid.NewGuid()));
    }

    [Fact]
    public void Issue4221_ReconciledWeightedAverageCanLieBetweenPriceTicks()
    {
        var h = new ExecHarness();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(priceIncrement: .5m));
        Report(h, null, 2m, 100.25m);
        Assert.Equal(100.25m, Assert.Single(h.Cache.PositionsOpen()).AvgPxOpen);
    }

    [Fact]
    public void Issue5842_GrowthOfNamedPositionUsesResidualFillCost()
    {
        var h = new ExecHarness(clientOms: OmsType.Hedging);
        h.FillMarket("ENTRY", OrderSide.Buy, "1.000", "100.00");
        var original = Assert.Single(h.Cache.PositionsOpen());
        Report(h, original.Id, 2m, 110m);
        var result = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal((original.Id, TestIds.Strategy, 2m, 110m),
            (result.Id, result.StrategyId, result.SignedQuantity, result.AvgPxOpen));
    }

    [Fact]
    public void Issue6009_QuietLocalStopExpiresAtItsOwnDeadline()
    {
        var h = new ExecHarness();
        var factory = new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, h.Clock);
        var deadline = h.Clock.Timestamp + TimeSpan.FromSeconds(4);
        var stop = factory.StopMarket(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1"), Price.Parse("100"),
            timeInForce: TimeInForce.Gtd, expireTime: deadline, emulationTrigger: TriggerType.LastPrice);
        h.Submit(stop);
        Assert.Equal(OrderStatus.Emulated, stop.Status);
        h.Clock.AdvanceAndRun(deadline);
        Assert.Equal(OrderStatus.Expired, stop.Status);
        Assert.Equal(deadline, stop.TsClosed);
        Assert.Empty(h.Client.Commands);
    }

    private sealed class Client(ExecHarness h) : ExecutionClientBase(new ClientId("ROUTER"), new Venue("DEFAULT"),
        TestIds.BinanceAccount, AccountType.Margin, null, OmsType.Netting, h.Services)
    {
        public bool FailSubmission { get; set; }
        public List<ClientOrderId> Canceled { get; } = [];
        public override Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct) =>
            FailSubmission ? Task.FromException(new InvalidOperationException("entry refused")) : Task.CompletedTask;
        public override Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct) => Task.CompletedTask;
        public override Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
        {
            Canceled.Add(command.ClientOrderId);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Issue4507_DefaultClientCanCancelWithinTheExplicitMarket()
    {
        var h = new ExecHarness();
        var wanted = h.SubmitAndAccept(TestOrders.Limit("wanted", TestIds.BtcUsdt, OrderSide.Buy, "1", "99"));
        h.SubmitAndAccept(TestOrders.Limit("other-market", TestIds.EthUsdt, OrderSide.Buy, "1", "99"));
        h.SubmitAndAccept(TestOrders.Limit("other-owner", TestIds.BtcUsdt, OrderSide.Buy, "1", "99", new StrategyId("Neighbor-001")));
        var routing = new Client(h);
        await routing.CancelAllOrdersAsync(new CancelAllOrders(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt,
            null, routing.ClientId, Guid.NewGuid(), h.Clock.Timestamp), default);
        Assert.Equal(wanted.ClientOrderId, Assert.Single(routing.Canceled));
    }

    [Fact]
    public async Task Issue4509_FailedParentSubmissionCannotReserveTheNextBracketsExits()
    {
        var h = new ExecHarness();
        var client = new Client(h) { FailSubmission = true };
        var released = new List<Order>();
        h.Bus.Register(Endpoints.OrderPolicyExecute, message => released.Add(((ReleaseHeldOrder)message).Command.Order));
        OrderList Bracket(decimal stop) => new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, h.Clock)
            .BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), new Price(stop, 2), Price.Parse("120.00"));
        SubmitOrderList Command(OrderList list) => new(TestIds.ModuleHost, TestIds.Strategy, list, null, null, client.ClientId,
            Guid.NewGuid(), h.Clock.Timestamp);
        var first = Bracket(80);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SubmitOrderListAsync(Command(first), default));
        Assert.False(client.HasHeldChildren(first.First.ClientOrderId));
        var retry = Bracket(90);
        Assert.Equal(first.First.ClientOrderId, retry.First.ClientOrderId);
        client.FailSubmission = false;
        await client.SubmitOrderListAsync(Command(retry), default);
        client.ReleaseHeldChildren(retry.First.ClientOrderId, h.Clock.Timestamp);
        Assert.Equal(retry.Orders.Skip(1), released);
    }

    // The hold on a bracket's exits is memory only: after a restart the cache has the list and no client has the hold.
    [Theory]
    [InlineData("cancel")]
    [InlineData("expire")]
    [InlineData("reject")]
    public void A_bracket_restored_without_its_hold_cancels_the_exits_with_an_unfilled_entry(string end)
    {
        var h = new ExecHarness();
        OrderList bracket = new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, h.Clock).BracketOrder(TestIds.BtcUsdt,
            OrderSide.Buy, Quantity.Parse("1.000"), new Price(80m, 2), Price.Parse("120.00"), entryPrice: Price.Parse("99.00"));
        foreach (Order order in bracket.Orders)
        {
            h.Cache.AddOrder(order);
        }

        h.Cache.AddOrderList(bracket);
        Order entry = bracket.First;
        h.Engine.Process(TestEvents.Submitted(entry));
        if (end != "reject")
        {
            h.Engine.Process(TestEvents.Accepted(entry, "V-1"));
        }

        switch (end)
        {
            case "cancel":
                h.Client.EmitCanceled(entry);
                break;
            case "expire":
                h.Client.EmitExpired(entry);
                break;
            default:
                h.Client.EmitRejected(entry, "refused");
                break;
        }

        Assert.All(bracket.Orders.Skip(1), exit => Assert.Equal(OrderStatus.Canceled, exit.Status));
    }

    // A denied list ends each of its orders itself, and an exit already on its way to the venue is not local to cancel.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ending_an_unfilled_entry_leaves_exits_that_are_not_held(bool denied)
    {
        var h = new ExecHarness();
        OrderList bracket = new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, h.Clock).BracketOrder(TestIds.BtcUsdt,
            OrderSide.Buy, Quantity.Parse("1.000"), new Price(80m, 2), Price.Parse("120.00"), entryPrice: Price.Parse("99.00"));
        foreach (Order order in bracket.Orders)
        {
            h.Cache.AddOrder(order);
        }

        h.Cache.AddOrderList(bracket);
        Order entry = bracket.First;
        if (denied)
        {
            foreach (Order order in bracket.Orders)
            {
                h.Engine.Process(new OrderDenied(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                    "NODE_STOPPING", Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));
            }

            Assert.All(bracket.Orders, order => Assert.Equal(OrderStatus.Denied, order.Status));
            return;
        }

        foreach (Order exit in bracket.Orders.Skip(1))
        {
            h.Submit(exit);
        }

        h.Engine.Process(TestEvents.Submitted(entry));
        h.Client.EmitCanceled(entry);

        Assert.All(bracket.Orders.Skip(1), exit => Assert.Equal(OrderStatus.Initialized, exit.Status));
    }

    private sealed class OwnedClock : IClock, IDisposable
    {
        private readonly TestClock _clock = new(TestOrders.T0);
        public int DisposeCount { get; private set; }
        public UnixNanos Timestamp => _clock.Timestamp;
        public DateTimeOffset UtcNow => _clock.UtcNow;
        public IReadOnlyList<string> TimerNames => _clock.TimerNames;
        public int TimerCount => _clock.TimerCount;
        public void RegisterDefaultHandler(Action<TimeEvent> handler) => _clock.RegisterDefaultHandler(handler);
        public void SetTimeAlert(string name, UnixNanos alertTime, Action<TimeEvent>? callback = null, bool allowPast = true) =>
            _clock.SetTimeAlert(name, alertTime, callback, allowPast);
        public void SetTimer(string name, TimeSpan interval, UnixNanos? start = null, UnixNanos? stop = null,
            Action<TimeEvent>? callback = null, bool fireImmediately = false) => _clock.SetTimer(name, interval, start, stop, callback, fireImmediately);
        public UnixNanos? NextTime(string name) => _clock.NextTime(name);
        public void CancelTimer(string name) => _clock.CancelTimer(name);
        public void CancelTimers() => _clock.CancelTimers();
        public void Dispose() => DisposeCount++;
    }

    [Fact]
    public void Issue4762_DisposalReleasesOtherEnginesAfterAModuleHookThrows()
    {
        var clock = new OwnedClock();
        var runtime = new Bytex.Core.TradingRuntime.TradingRuntime(new TradingRuntimeConfig { ModuleHostId = TestIds.ModuleHost }, clock);
        var module = new ProbeRuntimeModule { ThrowIn = "OnDispose" };
        runtime.ModuleHost.AddRuntimeModule(module);
        runtime.Start();
        var failure = Record.Exception(runtime.Dispose);
        Assert.NotNull(failure);
        Assert.Contains("OnDispose", failure.ToString());
        Assert.Equal(1, clock.DisposeCount);
        Assert.True(runtime.OrderCoordinator.IsDisposed);
        Assert.True(runtime.MarketDataService.IsDisposed);
        Assert.True(runtime.Portfolio.IsDisposed);
        runtime.Dispose();
        Assert.Equal(1, clock.DisposeCount);
    }

    [Fact]
    public void Issue5818_LateHistoryCannotCountAnAlreadyProcessedCandleAgain()
    {
        using var h = new TradingRuntimeHarness();
        var module = new ProbeRuntimeModule();
        h.TradingRuntime.ModuleHost.AddRuntimeModule(module);
        h.TradingRuntime.Start();
        var series = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        var indicator = new CountingIndicator("test");
        module.DoRegisterForBars(series, indicator);
        Bar Candle(int minutes) => new(series, Price.Parse("10"), Price.Parse("10"), Price.Parse("10"), Price.Parse("10"),
            Quantity.Parse("1"), TestOrders.T0 + TimeSpan.FromMinutes(minutes), TestOrders.T0 + TimeSpan.FromMinutes(minutes));
        module.HandleBar(Candle(2));
        module.HandleDataResponse(new DataResponse(Guid.NewGuid(), h.Client.ClientId, TestIds.Binance, typeof(Bar),
            [Candle(1), Candle(2), Candle(3)], h.Clock.Timestamp, module.RuntimeModuleId));
        module.HandleBar(Candle(4));
        Assert.Equal(3, indicator.Count);
    }
}
