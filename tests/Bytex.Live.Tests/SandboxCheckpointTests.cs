using System.Text.Json.Nodes;
using Bytex.Core.TradingRuntime;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Live.Persistence;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

public sealed class SandboxCheckpointTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private sealed class Rig : IAsyncDisposable
    {
        internal readonly TradingNode Node;
        internal readonly CurrencyPair Market = TestInstruments.BtcUsdt("FAKE");
        internal readonly ProbeStrategy Strategy;
        internal readonly FakeDataClientFactory Feed;
        internal SandboxExecutionClient Venue => (SandboxExecutionClient)Assert.Single(Node.ExecutionClients);
        internal Rig(string directory, bool halted = true, string owner = "PAPER-001", SandboxExecutionClientConfig? config = null)
        {
            Journal journal = new();
            Feed = new FakeDataClientFactory(journal);
            PluginRegistry registry = new();
            registry.AddDataClientFactory(Feed);
            registry.AddExecutionClientFactory(new SandboxExecutionClientFactory());
            Node = new(new TradingNodeConfig
            {
                TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox, ModuleHostId = new ModuleHostId(owner) },
                DataClients = [new ClientEntry("FAKE", "FAKE-DATA", new FakeDataClientConfig())],
                ExecutionClients = [new ClientEntry("SANDBOX", "FAKE", config ?? DefaultConfig)],
                Store = new NodeStoreConfig { Directory = directory, SaveInterval = TimeSpan.Zero },
                StartHalted = halted,
                HeartbeatInterval = TimeSpan.Zero,
            }, registry);
            Node.AddInstrument(Market);
            Strategy = new("Probe-001", journal, [Market.Id]) { SubscribeTo = Market.Id };
            Node.AddStrategy(Strategy);
        }

        internal Task Start() => Node.StartAsync().WaitAsync(Timeout);
        internal async Task Quote()
        {
            Feed.Created.Single().Client.Emit(TestInstruments.Quote(Market, 99m, 100m, Node.TradingRuntime.Clock.Timestamp));
            await Strategy.FirstQuote.Task.WaitAsync(Timeout);
        }

        internal Task<T> Read<T>(Func<T> read) => Node.Loop.InvokeAsync(read).WaitAsync(Timeout);
        public ValueTask DisposeAsync() => Node.DisposeAsync();
    }

    private static SandboxExecutionClientConfig DefaultConfig => new()
    {
        Venue = "FAKE", AccountType = AccountType.Cash, StartingBalances = ["10000 USDT"], MatchAgainstBook = false,
    };

    private sealed class TestDirectory : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("bytex-paper-checkpoint-").FullName;
        internal string Checkpoint => Directory.GetFiles(System.IO.Path.Combine(Path, "sandbox"), "*.json").Single();
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    [Fact]
    public async Task Cash_fill_and_resting_order_preserve_ownership_balances_and_cleanup_on_restart()
    {
        using TestDirectory dir = new();
        ClientOrderId resting;
        VenueOrderId venueId;
        decimal total;

        {
            await using Rig first = new(dir.Path, halted: false);
            await first.Start();
            await first.Quote();
            (resting, venueId, total) = await first.Read(() =>
            {
                Order market = first.Strategy.Orders.Market(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(1m));
                first.Strategy.Submit(market);
                Assert.Equal(OrderStatus.Filled, market.Status);
                Order limit = first.Strategy.Orders.Limit(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(.1m), first.Market.MakePrice(10m));
                first.Strategy.Submit(limit);
                Assert.Equal(OrderStatus.Accepted, limit.Status);
                Assert.False(first.Venue.VerifyCleanup(true));
                return (limit.ClientOrderId, limit.VenueOrderId!.Value, first.Node.TradingRuntime.Cache.Account(first.Venue.AccountId)!.Balances[Currencies.USDT].Total.Amount);
            });
        }

        await using Rig second = new(dir.Path);
        await second.Start();
        await second.Read(() =>
        {
            var cache = second.Node.TradingRuntime.Cache;
            Order limit = Assert.Single(cache.OrdersOpen());
            Assert.Equal(resting, limit.ClientOrderId);
            Assert.Equal(venueId, limit.VenueOrderId);
            second.Strategy.Modify(limit, price: second.Market.MakePrice(12m));
            Assert.Equal(10m, limit.Price!.Value.Value);
            Assert.IsType<Bytex.Core.Model.Events.OrderModifyRejected>(limit.Events.Last());
            Assert.Equal(second.Strategy.StrategyId, limit.StrategyId);
            Assert.Equal(1m, Assert.Single(cache.PositionsOpen()).SignedQuantity);
            Assert.Equal(total, cache.Account(second.Venue.AccountId)!.Balances[Currencies.USDT].Total.Amount);
            Assert.Equal(TradingState.Halted, second.Node.TradingRuntime.OrderPolicy.TradingState);
            Assert.False(second.Venue.VerifyCleanup(true));
            return true;
        });
        await second.Quote();
        await second.Read(() =>
        {
            second.Node.Resume();
            Assert.Equal(MatchingAgainst.Nothing, Assert.Single(second.Venue.Matching()).Against);
            Assert.Single(second.Node.TradingRuntime.Cache.PositionsOpen());
            Assert.Single(second.Node.TradingRuntime.Cache.OrdersOpen());
            second.Node.TradingRuntime.MarketDataService.Process(TestInstruments.Quote(second.Market, 104m, 105m,
                second.Node.TradingRuntime.Clock.Timestamp.Add(TimeSpan.FromMilliseconds(1))));
            ShutdownHelper.Flatten(second.Strategy, second.Node.TradingRuntime, true, true);
            Assert.True(second.Venue.VerifyCleanup(true));
            return true;
        });
    }

    [Fact]
    public async Task Recovery_close_cannot_start_without_an_owned_checkpoint()
    {
        using TestDirectory dir = new();
        await using Rig rig = new(dir.Path);
        rig.Node.Build();
        rig.Venue.RequireRecoveryCloseOnly();
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Start());
    }

    [Fact]
    public async Task Recovery_close_cancels_the_retained_order_before_matching_at_a_fresh_price()
    {
        using TestDirectory dir = new();
        await using (Rig first = new(dir.Path, halted: false))
        {
            await first.Start();
            await first.Quote();
            await first.Read(() =>
            {
                first.Strategy.Submit(first.Strategy.Orders.Market(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(1m)));
                first.Strategy.Submit(first.Strategy.Orders.Limit(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(.1m), first.Market.MakePrice(10m)));
                Assert.Single(first.Node.TradingRuntime.Cache.OrdersOpen());
                return true;
            });
        }
        await using Rig restored = new(dir.Path);
        restored.Node.Build();
        restored.Venue.RequireRecoveryCloseOnly();
        await restored.Start();
        await restored.Quote();
        await restored.Read(() =>
        {
            Assert.True(restored.Venue.RecoveryReady);
            Assert.True(restored.Node.IsHalted);
            Assert.Throws<InvalidOperationException>(restored.Node.Resume);
            Assert.Single(restored.Node.TradingRuntime.Cache.OrdersOpen());
            Assert.Single(restored.Node.TradingRuntime.Cache.PositionsOpen());
            restored.Node.Halt(cancelOrders: true, closePositions: true);
            Assert.True(restored.Venue.VerifyCleanup(true));
            Assert.True(restored.Node.IsHalted);
            Assert.Empty(restored.Node.TradingRuntime.Cache.PositionsOpen());
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_retries_cannot_spend_the_same_liquidity_twice(bool depth)
    {
        using TestDirectory dir = new();
        var config = DefaultConfig with { MatchAgainstBook = true };
        await using (Rig first = new(dir.Path, halted: false, config: config))
        {
            await first.Start();
            await first.Quote();
            await first.Read(() =>
            {
                first.Strategy.Submit(first.Strategy.Orders.Market(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(1m)));
                Assert.Equal(1m, Assert.Single(first.Node.TradingRuntime.Cache.PositionsOpen()).SignedQuantity);
                return true;
            });
        }
        await using Rig restored = new(dir.Path, config: config);
        restored.Node.Build();
        restored.Venue.RequireRecoveryCloseOnly();
        await restored.Start();
        await restored.Read(() =>
        {
            var runtime = restored.Node.TradingRuntime;
            var market = restored.Market;
            var start = runtime.Clock.Timestamp.Add(TimeSpan.FromSeconds(1));
            void Supply(int seconds)
            {
                var at = start.Add(TimeSpan.FromSeconds(seconds));
                var half = market.MakeQuantity(.5m);
                if (depth)
                {
                    runtime.MarketDataService.Process(new OrderBookDepth(market.Id,
                        [new BookLevel(market.MakePrice(99m), half)], [new BookLevel(market.MakePrice(100m), half)],
                        RecordFlags.Snapshot, (ulong)(seconds + 1), at, at));
                }
                else
                {
                    runtime.MarketDataService.Process(TestInstruments.Quote(market, 99m, 100m, at) with { BidSize = half });
                }
            }

            Supply(0);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                restored.Node.Halt(cancelOrders: true, closePositions: true);
                Assert.Equal(.5m, Assert.Single(runtime.Cache.PositionsOpen()).SignedQuantity);
                Assert.False(restored.Venue.VerifyCleanup(true));
            }
            Supply(1);
            restored.Node.Halt(cancelOrders: true, closePositions: true);
            Assert.True(restored.Venue.VerifyCleanup(true));
            Assert.Empty(runtime.Cache.PositionsOpen());
            return true;
        });
    }

    private sealed class StartupOrder : Bytex.Core.Trading.Strategy
    {
        private readonly CurrencyPair _market;
        public StartupOrder(CurrencyPair market) : base(new Bytex.Core.Trading.StrategyConfig { StrategyId = new StrategyId("Startup-001") }) => _market = market;
        internal Order? Attempt { get; private set; }

        protected override void OnStart()
        {
            Attempt = OrderFactory.Limit(_market.Id, OrderSide.Buy, _market.MakeQuantity(.1m), _market.MakePrice(10m));
            SubmitOrder(Attempt);
        }
    }

    [Fact]
    public async Task Starting_halted_denies_the_strategys_first_lifecycle_order()
    {
        using TestDirectory dir = new();
        await using Rig rig = new(dir.Path);
        StartupOrder startup = new(rig.Market);
        rig.Node.AddStrategy(startup);
        await rig.Start();
        Assert.Equal(OrderStatus.Denied, startup.Attempt!.Status);
        Assert.True(await rig.Read(() => rig.Venue.VerifyCleanup(true)));
    }

    [Fact]
    public async Task Failure_to_commit_checkpoint_halts_the_account_and_refuses_cleanup()
    {
        using TestDirectory dir = new();
        await using Rig rig = new(dir.Path, halted: false);
        await rig.Start();
        string checkpoint = dir.Checkpoint;
        File.Move(checkpoint, checkpoint + ".bak");
        Directory.CreateDirectory(checkpoint);
        Exception? error = await Record.ExceptionAsync(() => rig.Read(() => rig.Venue.VerifyCleanup(true)));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.False(await rig.Read(() => rig.Venue.VerifyCleanup(true)));
        Assert.Equal(TradingState.Halted, await rig.Read(() => rig.Node.TradingRuntime.OrderPolicy.TradingState));
    }

    [Fact]
    public void Strategy_id_generation_skips_recovered_orders_and_lists_with_a_frozen_clock()
    {
        var clock = new Bytex.Core.Timing.TestClock(UnixNanos.FromSeconds(1_700_000_000));
        using var runtime = new TradingRuntime(new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox }, clock);
        var probe = new ProbeStrategy();
        runtime.ModuleHost.AddStrategy(probe);
        var market = TestInstruments.BtcUsdt("FAKE");
        Order older = probe.Orders.Market(market.Id, OrderSide.Buy, market.MakeQuantity(.1m));
        runtime.Cache.AddOrder(older);
        var list = new OrderList(probe.Orders.GenerateOrderListId(), [older]);
        runtime.Cache.AddOrderList(list);
        // A restart in the same second can register the strategy before the venue restores the cache.
        probe.Orders.SetOrderIdCount(0);
        probe.Orders.SetListIdCount(0);
        Assert.NotEqual(older.ClientOrderId, probe.Orders.Market(market.Id, OrderSide.Buy, market.MakeQuantity(.1m)).ClientOrderId);
        Assert.NotEqual(list.Id, probe.Orders.GenerateOrderListId());
    }

    [Theory]
    [InlineData("lost")]
    [InlineData("unhalted")]
    [InlineData("foreign")]
    [InlineData("metadata")]
    [InlineData("corrupt")]
    [InlineData("balance")]
    public async Task A_new_generation_refuses_missing_foreign_or_unverifiable_state(string fault)
    {
        using TestDirectory dir = new();
        await using (Rig first = new(dir.Path)) { await first.Start(); }
        string checkpoint = dir.Checkpoint;
        if (fault == "lost")
        {
            File.Delete(checkpoint);
        }
        if (fault is "corrupt" or "balance")
        {
            JsonNode document = JsonNode.Parse(await File.ReadAllTextAsync(checkpoint))!;
            if (fault == "corrupt")
            {
                document["version"] = -1;
            }
            else
            {
                document["venue"]!["balances"]![0]!["amount"] = 42;
            }
            await File.WriteAllTextAsync(checkpoint, document.ToJsonString());
        }
        byte[]? previous = File.Exists(checkpoint) ? await File.ReadAllBytesAsync(checkpoint) : null;
        await using Rig second = new(dir.Path, halted: fault != "unhalted", owner: fault == "foreign" ? "PAPER-002" : "PAPER-001",
            config: fault == "metadata" ? DefaultConfig with { DefaultLeverage = 3m } : null);
        await Assert.ThrowsAsync<InvalidDataException>(() => second.Start());
        if (previous is null)
        {
            Assert.False(File.Exists(checkpoint));
        }
        else
        {
            Assert.Equal(previous, await File.ReadAllBytesAsync(checkpoint));
        }
    }

    [Fact]
    public async Task A_running_durable_account_has_one_writer_and_refuses_a_competing_node()
    {
        using TestDirectory dir = new();
        await using Rig first = new(dir.Path);
        await first.Start();
        await using Rig other = new(dir.Path);
        await Assert.ThrowsAsync<IOException>(() => other.Start());
        Assert.True(await first.Read(() => first.Venue.VerifyCleanup(true)));
    }

    [Fact]
    public async Task A_base_currency_balance_without_a_position_cannot_produce_a_close_receipt()
    {
        using TestDirectory dir = new();
        await using Rig first = new(dir.Path, config: DefaultConfig with { StartingBalances = ["1000 USDT", "0.001 BTC"] });
        await first.Start();
        Assert.True(await first.Read(() => first.Venue.VerifyCleanup(false)));
        Assert.False(await first.Read(() => first.Venue.VerifyCleanup(true)));
    }

    [Fact]
    public async Task Recovery_close_halt_cancels_orders_across_all_strategies_before_closing_positions()
    {
        using TestDirectory dir = new();
        CurrencyPair market = TestInstruments.BtcUsdt("FAKE");

        TradingNode BuildNode(bool halted, out ProbeStrategy firstStrategy, out ProbeStrategy secondStrategy, out FakeDataClientFactory feed)
        {
            Journal journal = new();
            feed = new FakeDataClientFactory(journal);
            PluginRegistry registry = new();
            registry.AddDataClientFactory(feed);
            registry.AddExecutionClientFactory(new SandboxExecutionClientFactory());
            TradingNode node = new(new TradingNodeConfig
            {
                TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox, ModuleHostId = new ModuleHostId("PAPER-001") },
                DataClients = [new ClientEntry("FAKE", "FAKE-DATA", new FakeDataClientConfig())],
                ExecutionClients = [new ClientEntry("SANDBOX", "FAKE", DefaultConfig)],
                Store = new NodeStoreConfig { Directory = dir.Path, SaveInterval = TimeSpan.Zero },
                StartHalted = halted,
                HeartbeatInterval = TimeSpan.Zero,
            }, registry);
            node.AddInstrument(market);
            firstStrategy = new("Probe-001", journal, [market.Id]) { SubscribeTo = market.Id };
            secondStrategy = new("Probe-002", journal) { SubscribeTo = market.Id };
            node.AddStrategy(firstStrategy);
            node.AddStrategy(secondStrategy);
            return node;
        }

        await using (TradingNode first = BuildNode(false, out ProbeStrategy s1, out ProbeStrategy s2, out FakeDataClientFactory feed1))
        {
            await first.StartAsync().WaitAsync(Timeout);
            feed1.Created.Single().Client.Emit(TestInstruments.Quote(market, 99m, 100m, first.TradingRuntime.Clock.Timestamp));
            await s1.FirstQuote.Task.WaitAsync(Timeout);
            await s2.FirstQuote.Task.WaitAsync(Timeout);
            await first.Loop.InvokeAsync(() =>
            {
                s1.Submit(s1.Orders.Market(market.Id, OrderSide.Buy, market.MakeQuantity(1m)));
                s2.Submit(s2.Orders.Limit(market.Id, OrderSide.Buy, market.MakeQuantity(.1m), market.MakePrice(10m)));
                Assert.Single(first.TradingRuntime.Cache.PositionsOpen());
                Assert.Single(first.TradingRuntime.Cache.OrdersOpen());
            }).WaitAsync(Timeout);
        }

        await using TradingNode restored = BuildNode(true, out ProbeStrategy rs1, out ProbeStrategy rs2, out FakeDataClientFactory feed2);
        restored.Build();
        SandboxExecutionClient venue = (SandboxExecutionClient)Assert.Single(restored.ExecutionClients);
        venue.RequireRecoveryCloseOnly();
        await restored.StartAsync().WaitAsync(Timeout);
        feed2.Created.Single().Client.Emit(TestInstruments.Quote(market, 99m, 100m, restored.TradingRuntime.Clock.Timestamp));
        await rs1.FirstQuote.Task.WaitAsync(Timeout);
        await rs2.FirstQuote.Task.WaitAsync(Timeout);

        await restored.Loop.InvokeAsync(() =>
        {
            restored.Halt(cancelOrders: true, closePositions: true);
            Assert.True(venue.VerifyCleanup(true));
            Assert.True(restored.IsHalted);
            Assert.Empty(restored.TradingRuntime.Cache.OrdersOpen());
            Assert.Empty(restored.TradingRuntime.Cache.PositionsOpen());
        }).WaitAsync(Timeout);
    }

    [Fact]
    public async Task Recovery_close_stop_async_flattens_positions_through_recovery_reduction()
    {
        using TestDirectory dir = new();
        await using (Rig first = new(dir.Path, halted: false))
        {
            await first.Start();
            await first.Quote();
            await first.Read(() =>
            {
                first.Strategy.Submit(first.Strategy.Orders.Market(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(1m)));
                first.Strategy.Submit(first.Strategy.Orders.Limit(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(.1m), first.Market.MakePrice(10m)));
                return true;
            });
        }

        Journal journal = new();
        FakeDataClientFactory feed = new(journal);
        PluginRegistry registry = new();
        registry.AddDataClientFactory(feed);
        registry.AddExecutionClientFactory(new SandboxExecutionClientFactory());
        CurrencyPair market = TestInstruments.BtcUsdt("FAKE");
        await using TradingNode restored = new(new TradingNodeConfig
        {
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox, ModuleHostId = new ModuleHostId("PAPER-001") },
            DataClients = [new ClientEntry("FAKE", "FAKE-DATA", new FakeDataClientConfig())],
            ExecutionClients = [new ClientEntry("SANDBOX", "FAKE", DefaultConfig)],
            Store = new NodeStoreConfig { Directory = dir.Path, SaveInterval = TimeSpan.Zero },
            StartHalted = true,
            CancelOrdersOnStop = true,
            ClosePositionsOnStop = true,
            HeartbeatInterval = TimeSpan.Zero,
        }, registry);
        restored.AddInstrument(market);
        ProbeStrategy strategy = new("Probe-001", journal, [market.Id]) { SubscribeTo = market.Id };
        restored.AddStrategy(strategy);
        restored.Build();
        SandboxExecutionClient venue = (SandboxExecutionClient)Assert.Single(restored.ExecutionClients);
        venue.RequireRecoveryCloseOnly();
        await restored.StartAsync().WaitAsync(Timeout);
        feed.Created.Single().Client.Emit(TestInstruments.Quote(market, 99m, 100m, restored.TradingRuntime.Clock.Timestamp));
        await strategy.FirstQuote.Task.WaitAsync(Timeout);

        await restored.StopAsync().WaitAsync(Timeout);
        Assert.Empty(restored.TradingRuntime.Cache.OrdersOpen());
        Assert.Empty(restored.TradingRuntime.Cache.PositionsOpen());
        Assert.Equal(0m, venue.Exchange.NetPosition(market.Id));
    }
}
