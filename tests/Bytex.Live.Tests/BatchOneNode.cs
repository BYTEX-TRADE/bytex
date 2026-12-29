using Bytex.Core.Adapters;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Live.Control;
using Bytex.Live.Persistence;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

public sealed class BatchOneNode
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);
    private static readonly CurrencyPair Spot = TestInstruments.BtcUsdt();
    private static readonly UnixNanos Epoch = UnixNanos.FromSeconds(1_730_210_000);

    private static SandboxExecutionClient Paper(TradingRuntime runtime, CurrencyPair market)
    {
        runtime.Cache.AddInstrument(market);
        return new SandboxExecutionClient(new ClientId(market.Id.Venue + "-paper"),
            new SandboxExecutionClientConfig { Venue = market.Id.Venue.Value, StartingBalances = ["50000 USDT", "5 BTC"],
                SubscribeOrderBook = false }, runtime.Services);
    }

    [Theory]
    [InlineData(TriggerType.IndexPrice)]
    [InlineData(TriggerType.MarkPrice)]
    public async Task Issue3458_ReferenceSpecificStop(TriggerType type)
    {
        TestClock clock = new(Epoch);
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, clock);
        var venue = Paper(runtime, Spot);
        runtime.AddExecutionClient(venue);
        ProbeStrategy owner = new();
        runtime.ModuleHost.AddStrategy(owner);
        runtime.Start();
        await venue.ConnectAsync(CancellationToken.None);
        runtime.MarketDataService.OnData(TestInstruments.Quote(Spot, 99m, 100m, Epoch));
        var order = owner.Orders.StopMarket(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1), Spot.MakePrice(105), type);
        owner.Submit(order);
        void Cross(TriggerType reference)
        {
            clock.SetTime(clock.Timestamp.Add(TimeSpan.FromSeconds(1)));
            UnixNanos now = clock.Timestamp;
            IData update = reference == TriggerType.MarkPrice
                ? new MarkPriceUpdate(Spot.Id, Spot.MakePrice(107), now, now)
                : new IndexPriceUpdate(Spot.Id, Spot.MakePrice(107), now, now);
            runtime.MarketDataService.OnData(update);
        }

        Cross(type == TriggerType.MarkPrice ? TriggerType.IndexPrice : TriggerType.MarkPrice);
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Cross(type);
        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Single(order.Events.OfType<OrderFilled>());
    }

    [Fact]
    public async Task Issue5429_DeepDeltaCannotRestoreDepth()
    {
        TestClock clock = new(Epoch);
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, clock);
        var venue = Paper(runtime, Spot);
        runtime.AddExecutionClient(venue);
        ProbeStrategy owner = new();
        runtime.ModuleHost.AddStrategy(owner);
        runtime.Start();
        await venue.ConnectAsync(CancellationToken.None);
        void Depth(ulong sequence)
        {
            var now = clock.Timestamp;
            runtime.MarketDataService.OnData(new OrderBookDepth(Spot.Id, [new(Spot.MakePrice(99), Spot.MakeQuantity(2))],
                [new(Spot.MakePrice(100), Spot.MakeQuantity(2))], RecordFlags.Snapshot, sequence, now, now));
        }

        Depth(1);
        venue.RequireFreshMarket();
        var later = Epoch.Add(TimeSpan.FromSeconds(2));
        clock.SetTime(later);
        runtime.MarketDataService.OnData(new OrderBookDelta(Spot.Id, BookAction.Update,
            new BookOrder(OrderSide.Sell, Spot.MakePrice(118), Spot.MakeQuantity(1), 8), RecordFlags.None, 2, later, later));
        Assert.Equal(MatchingAgainst.Nothing, Assert.Single(venue.Matching()).Against);
        clock.SetTime(later.Add(TimeSpan.FromSeconds(1)));
        Depth(3);
        var order = owner.Orders.Market(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1));
        owner.Submit(order);
        Assert.Equal(100m, Assert.Single(order.Events.OfType<OrderFilled>()).LastPx.Value);
    }

    private static FakeExecutionClient Register(TradingNode node, CurrencyPair market, Journal? journal = null)
    {
        node.TradingRuntime.Cache.AddInstrument(market);
        var venue = new FakeExecutionClient(new ClientId(market.Id.Venue.Value), market.Id.Venue, node.TradingRuntime.Services, journal ?? new());
        node.AddExecutionClient(venue);
        return venue;
    }

    private static ExecutionMassStatus Account(FakeExecutionClient venue, bool position = false, bool order = false)
    {
        return new(venue.ClientId, venue.AccountId, venue.Venue,
            order ? [new OrderStatusReport(venue.AccountId, Spot.Id, new ClientOrderId("outside"), new VenueOrderId("resting"),
                OrderSide.Buy, OrderType.Limit, TimeInForce.Gtc, OrderStatus.Accepted, Spot.MakeQuantity(1), Spot.MakeQuantity(0),
                Epoch, Epoch, Epoch, Guid.NewGuid(), Price: Spot.MakePrice(80))] : [],
            [], position ? [new PositionStatusReport(venue.AccountId, Spot.Id, PositionSide.Long, Spot.MakeQuantity(1),
                Epoch, Epoch, Guid.NewGuid(), AvgPxOpen: 100m)] : [], Epoch, Guid.NewGuid());
    }

    [Fact]
    public async Task Issue4232_OneStartupWithOverlappingCallers()
    {
        await using TradingNode node = new(new());
        Journal journal = new();
        var client = Register(node, Spot, journal);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Answer = async ct =>
        {
            entered.TrySetResult();
            await resume.Task.WaitAsync(ct);
            return Account(client);
        };
        Task first = node.StartAsync();
        await entered.Task.WaitAsync(Timeout);
        Task second = node.StartAsync();
        await node.Loop.InvokeAsync(() => { });
        resume.SetResult();
        await Task.WhenAll(first, second).WaitAsync(Timeout);
        Assert.Single(journal.Snapshot(), s => s == "exec.connect");
        Assert.Single(client.MassStatusSince);
    }

    [Fact]
    public async Task Issue3662_HaltClosesRecoveredExternalInventory()
    {
        await using TradingNode node = new(new());
        var venue = Register(node, Spot);
        venue.MassStatus = Account(venue, position: true);
        venue.MarketFillPrice = 103;
        await node.StartAsync();
        Assert.Single(node.TradingRuntime.Cache.PositionsOpen());
        node.Halt(closePositions: true);
        await node.Loop.InvokeAsync(() => { });
        Assert.True(Assert.Single(venue.Submitted).Order.IsReduceOnly);
        await node.Loop.InvokeAsync(() => { });
        Assert.Empty(node.TradingRuntime.Cache.PositionsOpen());
    }

    [Fact]
    public async Task Issue5820_StopBlocksStrategyDuringCancellation()
    {
        await using TradingNode node = new(new TradingNodeConfig { CancelOrdersOnStop = true });
        var venue = Register(node, Spot);
        ProbeStrategy owner = new();
        node.AddStrategy(owner);
        await node.StartAsync();
        await node.Loop.InvokeAsync(() => owner.Submit(owner.Orders.Limit(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1), Spot.MakePrice(85))));
        await node.Loop.InvokeAsync(() => { });
        Task stop = node.StopAsync();
        await node.Loop.InvokeAsync(() => owner.Submit(owner.Orders.Market(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1))));
        await stop.WaitAsync(Timeout);
        Assert.Single(venue.Submitted);
        Assert.Empty(node.TradingRuntime.Cache.OrdersOpen());
    }

    [Fact]
    public async Task Issue5990_OtherVenueCannotInvalidateQuietReport()
    {
        await using TradingNode node = new(new TradingNodeConfig { ReconcileOnStart = false, ReconciliationInterval = TimeSpan.FromMilliseconds(250) });
        var quiet = Register(node, Spot);
        var otherMarket = TestInstruments.BtcUsdt("ALT");
        var busy = Register(node, otherMarket);
        busy.MarketFillPrice = 100;
        ProbeStrategy owner = new();
        node.AddStrategy(owner);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource checkedSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        quiet.Answer = async ct =>
        {
            if (!entered.TrySetResult()) { return null; }
            await resume.Task.WaitAsync(ct);
            return Account(quiet, position: true);
        };
        busy.Answer = _ =>
        {
            checkedSecond.TrySetResult();
            return Task.FromResult<ExecutionMassStatus?>(null);
        };
        await node.StartAsync();
        await entered.Task.WaitAsync(Timeout);
        await node.Loop.InvokeAsync(() => owner.Submit(owner.Orders.Market(otherMarket.Id, OrderSide.Buy, otherMarket.MakeQuantity(1))));
        await node.Loop.InvokeAsync(() => { });
        resume.SetResult();
        await checkedSecond.Task.WaitAsync(Timeout);
        var accounts = await node.Loop.InvokeAsync(() => node.TradingRuntime.Cache.PositionsOpen().Select(p => p.AccountId).ToArray());
        Assert.Contains(busy.AccountId, accounts);
        Assert.Contains(quiet.AccountId, accounts);
        Assert.Equal(2, accounts.Length);
    }

    private static string Pipe() => "batch-" + Guid.NewGuid().ToString("N")[..12];

    private static async Task<string> Next(IAsyncEnumerator<ControlMessage> replies)
    {
        while (await replies.MoveNextAsync())
        {
            if (replies.Current.Type != ControlProtocol.Event) { return replies.Current.Type; }
        }

        throw new EndOfStreamException();
    }

    [Fact]
    public async Task Issue4840_OperatorCancelIncludesOutsideOrders()
    {
        await using TradingNode node = new(new());
        var venue = Register(node, Spot);
        venue.MassStatus = Account(venue, order: true);
        ProbeStrategy owner = new();
        node.AddStrategy(owner);
        await node.StartAsync();
        await node.Loop.InvokeAsync(() => owner.Submit(owner.Orders.Limit(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1), Spot.MakePrice(95))));
        await node.Loop.InvokeAsync(() => { });
        Assert.Equal(2, node.TradingRuntime.Cache.OrdersOpenCount());
        string name = Pipe();
        await using NodeControlServer server = new(name, node, TimeSpan.Zero);
        server.Start();
        using CancellationTokenSource deadline = new(Timeout);
        await using var control = await NodeControlClient.ConnectAsync(name, Timeout);
        await using var replies = control.ReadAsync(deadline.Token).GetAsyncEnumerator();
        Assert.Equal(ControlProtocol.Hello, await Next(replies));
        await control.CancelAllAsync();
        await control.RequestStatusAsync();
        Assert.Equal(ControlProtocol.Status, await Next(replies));
        await node.Loop.InvokeAsync(() => { });
        Assert.Empty(node.TradingRuntime.Cache.OrdersOpen());
        Assert.Equal(2, node.TradingRuntime.Cache.OrdersClosedCount());
    }

    [Fact]
    public async Task Issue5378_ControlOnlyStopWaitsForLateFill()
    {
        await using TradingNode node = new(new());
        Journal journal = new();
        var venue = Register(node, Spot, journal);
        venue.MassStatus = Account(venue, position: true);
        await node.StartAsync();
        string name = Pipe();
        await using NodeControlServer server = new(name, node, TimeSpan.Zero);
        TaskCompletionSource notified = new(TaskCreationOptions.RunContinuationsAsynchronously);
        server.StopRequested += (_, close) => { if (close) { notified.TrySetResult(); } };
        server.Start();
        await using var control = await NodeControlClient.ConnectAsync(name, Timeout);
        await control.StopAsync(cancelOrders: false, closePositions: true);
        await notified.Task.WaitAsync(Timeout);
        TaskCompletionSource<OrderSubmitted> submitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await node.Loop.InvokeAsync(() => node.TradingRuntime.MessageBus.Subscribe(Topics.AllOrderEvents,
            e => { if (e is OrderSubmitted order) { submitted.TrySetResult(order); } }));
        Task stop = node.StopAsync();
        Task first = await Task.WhenAny(stop, submitted.Task).WaitAsync(Timeout);
        Assert.True(first == submitted.Task, "The node disconnected before the control close reached the simulated venue.");
        var close = Assert.Single(venue.Submitted);
        Assert.True(close.Order.IsReduceOnly);
        Assert.DoesNotContain("exec.disconnect", journal.Snapshot());
        await node.Loop.InvokeAsync(() =>
        {
            var o = close.Order;
            var time = node.TradingRuntime.Clock.Timestamp;
            node.TradingRuntime.OrderCoordinator.Process(new OrderFilled(o.ModuleHostId, o.StrategyId, o.MarketKey,
                o.ClientOrderId, o.VenueOrderId, venue.AccountId, new TradeId("delayed-close"), close.PositionId, o.Side, o.Type,
                o.Quantity, Spot.MakePrice(102), Currencies.USDT, Money.Zero(Currencies.USDT), LiquiditySide.Taker,
                Guid.NewGuid(), time, time));
        });
        await stop.WaitAsync(Timeout);
        Assert.Empty(node.TradingRuntime.Cache.PositionsOpen());
        Assert.Contains("exec.disconnect", journal.Snapshot());
    }

    [Fact]
    public async Task Issue5880_DelayedStatusBelongsToOldSession()
    {
        await using TradingNode node = new(new());
        await node.StartAsync();
        string name = Pipe();
        await using NodeControlServer server = new(name, node, TimeSpan.Zero);
        TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        server.StopRequested += (_, _) => read.TrySetResult();
        server.Start();
        using CancellationTokenSource deadline = new(Timeout);
        using ManualResetEventSlim release = new();
        node.Loop.Post(() => { release.Wait(Timeout); });
        try
        {
            await using (var first = await NodeControlClient.ConnectAsync(name, Timeout))
            {
                await first.RequestStatusAsync();
                await first.StopAsync(false, false);
                await read.Task.WaitAsync(Timeout);
            }

            await using var second = await NodeControlClient.ConnectAsync(name, Timeout);
            await using var replies = second.ReadAsync(deadline.Token).GetAsyncEnumerator();
            Assert.Equal(ControlProtocol.Hello, await Next(replies));
            release.Set();
            await second.RequestViewAsync();
            Assert.Equal(ControlProtocol.View, await Next(replies));
        }
        finally
        {
            release.Set();
        }
    }

    private sealed class DelayedOutput : MemoryStream
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            await base.WriteAsync(buffer, cancellationToken);
        }
    }

    [Fact]
    public async Task Issue4636_SerializeConcurrentOperatorWrites()
    {
        await using DelayedOutput pipe = new();
        var constructor = typeof(NodeControlClient).GetConstructor(System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic, null, [typeof(Stream)], null)!;
        await using NodeControlClient client = (NodeControlClient)constructor.Invoke([pipe]);
        Task first = client.RequestStatusAsync();
        await pipe.Started.Task.WaitAsync(Timeout);
        Task halt;
        try
        {
            halt = client.HaltAsync();
        }
        finally
        {
            pipe.Release.TrySetResult();
            await first;
        }

        await halt;
        string[] lines = System.Text.Encoding.UTF8.GetString(pipe.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(new[] { ControlProtocol.CmdStatus, ControlProtocol.CmdHalt }, lines.Select(line => ControlMessage.Parse(line)!.Type));
    }

    private sealed class RestoredQueue : Strategy
    {
        private int _queued;
        public RestoredQueue() : base(new StrategyConfig { StrategyId = new StrategyId("Restore-001") }) { }
        public int Restores { get; private set; }

        protected override void OnLoad(IDictionary<string, byte[]> state)
        {
            Restores++;
            _queued += state["work"][0];
        }

        protected override void OnStart()
        {
            while (_queued > 0)
            {
                _queued--;
                SubmitOrder(OrderFactory.Limit(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1), Spot.MakePrice(80)));
            }
        }
    }

    [Fact]
    public async Task Issue6013_ColdStartLoadsQueueOnlyOnce()
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("bytex-state-");
        try
        {
            await using TradingNode node = new(new TradingNodeConfig
            {
                Store = new NodeStoreConfig { Directory = temp.FullName, RestoreState = true, SaveInterval = TimeSpan.Zero },
            });
            var venue = Register(node, Spot);
            RestoredQueue strategy = new();
            node.AddStrategy(strategy);
            node.Store!.SaveState(strategy.RuntimeModuleId, new Dictionary<string, byte[]> { ["work"] = [1] });
            await node.Store.FlushAsync();
            await node.StartAsync();
            Assert.Equal(1, strategy.Restores);
            Assert.Single(venue.Submitted);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3597_TwoRecoveryVenuesCloseIndependently(bool halt)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("bytex-recover-");
        try
        {
            var markets = new[] { Spot, TestInstruments.BtcUsdt("ALT") };
            TradingNode Node(bool recover) => new(new TradingNodeConfig
            {
                TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox },
                Store = new NodeStoreConfig { Directory = temp.FullName, SaveInterval = TimeSpan.Zero },
                StartHalted = recover,
                ClosePositionsOnStop = recover && !halt,
            });
            async Task<ProbeStrategy> Connect(TradingNode node, bool recover)
            {
                ProbeStrategy strategy = new();
                node.AddStrategy(strategy);
                foreach (var market in markets)
                {
                    var venue = Paper(node.TradingRuntime, market);
                    node.AddExecutionClient(venue);
                    if (recover) { venue.RequireRecoveryCloseOnly(); }
                }

                await node.StartAsync();
                await node.Loop.InvokeAsync(() =>
                {
                    foreach (var market in markets)
                    {
                        var now = node.TradingRuntime.Clock.Timestamp;
                        node.TradingRuntime.MarketDataService.OnData(TestInstruments.Quote(market, 99m, 100m, now));
                        if (!recover) { strategy.Submit(strategy.Orders.Market(market.Id, OrderSide.Buy, market.MakeQuantity(1))); }
                    }
                });
                await node.Loop.InvokeAsync(() => { });
                return strategy;
            }

            await using (var initial = Node(false))
            {
                await Connect(initial, false);
                Assert.Equal(2, initial.TradingRuntime.Cache.PositionsOpenCount());
                await initial.Loop.InvokeAsync(() =>
                {
                    foreach (var market in markets)
                    {
                        initial.TradingRuntime.MarketDataService.OnData(TestInstruments.Quote(market, 99m, 100m, initial.TradingRuntime.Clock.Timestamp));
                    }
                });
                await initial.StopAsync();
            }

            await using var restored = Node(true);
            await Connect(restored, true);
            Assert.Equal(2, restored.TradingRuntime.Cache.PositionsOpenCount());
            if (halt)
            {
                restored.Halt(closePositions: true);
                await restored.Loop.InvokeAsync(() => { });
                await restored.Loop.InvokeAsync(() => { });
            }
            else
            {
                await restored.StopAsync();
            }

            Assert.Empty(restored.TradingRuntime.Cache.PositionsOpen());
            Assert.Equal(2, restored.TradingRuntime.Cache.Orders().Count(o => o.IsReduceOnly && o.Status == OrderStatus.Filled));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
