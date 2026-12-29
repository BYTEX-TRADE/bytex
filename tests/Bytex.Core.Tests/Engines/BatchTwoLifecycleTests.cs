using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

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

    [Fact]
    public void Issue4762_DisposalReleasesOtherEnginesAfterAModuleHookThrows()
    {
        var h = new TradingRuntimeHarness();
        var module = new ProbeRuntimeModule { ThrowIn = "OnDispose" };
        h.TradingRuntime.ModuleHost.AddRuntimeModule(module);
        h.TradingRuntime.Start();
        var failure = Record.Exception(h.TradingRuntime.Dispose);
        Assert.NotNull(failure);
        Assert.Contains("OnDispose", failure.ToString());
        Assert.True(h.TradingRuntime.OrderCoordinator.IsDisposed);
        Assert.True(h.TradingRuntime.MarketDataService.IsDisposed);
        Assert.True(h.TradingRuntime.Portfolio.IsDisposed);
        h.TradingRuntime.Dispose();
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
