using System.Text.Json.Nodes;
using Bytex.Live.Control;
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

    [Theory]
    [InlineData("hostOrders")]
    [InlineData("hostPositions")]
    [InlineData("balances")]
    [InlineData("orders")]
    [InlineData("positions")]
    [InlineData("owners")]
    public async Task Issue5089_Null_checkpoint_lists_are_refused_before_recovery(string section)
    {
        using TestDirectory dir = new();
        await using (Rig writer = new(dir.Path)) { await writer.Start(); }
        string path = dir.Checkpoint;
        var raw = await File.ReadAllTextAsync(path);
        var document = JsonNode.Parse(raw)!.AsObject();
        var container = section.StartsWith("host", StringComparison.Ordinal) ? document : document["venue"]!.AsObject();
        Assert.True(container.ContainsKey(section));
        container[section] = null;
        string malformed = document.ToJsonString();
        await File.WriteAllTextAsync(path, malformed);
        await using (Rig reader = new(dir.Path))
        {
            var failure = await Assert.ThrowsAsync<InvalidDataException>(() => reader.Start());
            Assert.Contains("collection", failure.Message, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(malformed, await File.ReadAllTextAsync(path));
        await File.WriteAllTextAsync(path, raw);
        await using Rig restored = new(dir.Path);
        await restored.Start();
        Assert.True(restored.Venue.IsConnected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue2917_A_single_recovery_halt_cancels_every_owners_orders_before_the_first_exit(bool longFirst)
    {
        using TestDirectory dir = new();
        await using (Rig first = new(dir.Path, halted: false))
        {
            ProbeStrategy other = new("Other-002");
            first.Node.AddStrategy(other);
            await first.Start();
            await first.Quote();
            await first.Read(() =>
            {
                ProbeStrategy buyer = longFirst ? first.Strategy : other;
                ProbeStrategy maker = longFirst ? other : first.Strategy;
                buyer.Submit(buyer.Orders.Market(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(1m)));
                maker.Submit(maker.Orders.Limit(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(.1m), first.Market.MakePrice(10m)));
                Assert.Single(first.Node.TradingRuntime.Cache.OrdersOpen());
                return true;
            });
        }

        await using Rig restored = new(dir.Path);
        restored.Node.AddStrategy(new ProbeStrategy("Other-002"));
        restored.Node.Build();
        restored.Venue.RequireRecoveryCloseOnly();
        await restored.Start();
        await restored.Quote();
        await restored.Read(() =>
        {
            var cache = restored.Node.TradingRuntime.Cache;
            Order retained = Assert.Single(cache.OrdersOpen());
            Assert.NotEqual(retained.StrategyId, Assert.Single(cache.PositionsOpen()).StrategyId);
            restored.Node.Halt(cancelOrders: true, closePositions: true);
            Assert.Equal(OrderStatus.Canceled, retained.Status);
            Assert.True(restored.Venue.VerifyCleanup(true));
            Assert.Empty(cache.PositionsOpen());
            Assert.Single(cache.Orders(), o => o.Side == OrderSide.Sell && o.Status == OrderStatus.Filled);
            return true;
        });
    }

    [Fact]
    public async Task Issue3192_A_refused_recovery_resume_leaves_the_control_connection_usable()
    {
        using TestDirectory dir = new();
        await using (Rig original = new(dir.Path, halted: false))
        {
            await original.Start();
            await original.Quote();
            await original.Read(() =>
            {
                original.Strategy.Submit(original.Strategy.Orders.Market(original.Market.Id, OrderSide.Buy, original.Market.MakeQuantity(1m)));
                return true;
            });
        }

        await using Rig restored = new(dir.Path);
        restored.Node.Build();
        restored.Venue.RequireRecoveryCloseOnly();
        await restored.Start();
        await restored.Quote();
        string channel = "ctl-" + Guid.NewGuid().ToString("N")[..8];
        await using NodeControlServer server = new(channel, restored.Node, TimeSpan.FromMinutes(10));
        server.Start();
        await using NodeControlClient client = await NodeControlClient.ConnectAsync(channel, Timeout);
        using CancellationTokenSource deadline = new(Timeout);
        await using var messages = client.ReadAsync(deadline.Token).GetAsyncEnumerator();
        async Task<System.Text.Json.JsonElement> Next(string type)
        {
            while (await messages.MoveNextAsync())
            {
                if (messages.Current.Type == type) { return messages.Current.Payload?.Clone() ?? default; }
            }
            throw new Xunit.Sdk.XunitException($"Server closed before {type}.");
        }

        await Next(ControlProtocol.Hello);
        await client.ResumeAsync();
        var refusal = await Next(ControlProtocol.Strategies);
        Assert.False(refusal.GetProperty("done").GetBoolean());
        Assert.False(string.IsNullOrEmpty(refusal.GetProperty("refused").GetString()));
        await client.RequestStatusAsync();
        Assert.True((await Next(ControlProtocol.Status)).GetProperty("halted").GetBoolean());
        await client.HaltAsync(cancelOrders: true, closePositions: true);
        await Next(ControlProtocol.Status);
        Assert.True(await restored.Read(() => restored.Venue.VerifyCleanup(true)));
        TaskCompletionSource<bool> stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        server.StopRequested += (cancel, close) => stop.TrySetResult(!cancel && !close);
        await client.StopAsync(cancelOrders: false, closePositions: false);
        Assert.True(await stop.Task.WaitAsync(Timeout));
        await restored.Node.StopAsync().WaitAsync(Timeout);
        Assert.False(restored.Node.IsRunning);
    }

    [Fact]
    public async Task Issue2779_Protective_local_stop_is_durable_before_the_next_venue_event()
    {
        using TestDirectory dir = new();
        ClientOrderId held;
        await using (Rig first = new(dir.Path, halted: false))
        {
            await first.Start();
            await first.Quote();
            held = await first.Read(() =>
            {
                first.Strategy.Submit(first.Strategy.Orders.Market(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(1m)));
                Order stop = first.Strategy.Orders.StopMarket(first.Market.Id, OrderSide.Sell, first.Market.MakeQuantity(1m),
                    first.Market.MakePrice(85m), emulationTrigger: TriggerType.BidAsk);
                first.Strategy.Submit(stop);
                Assert.True(stop.IsEmulated);
                Assert.Contains(stop.ClientOrderId.Value, File.ReadAllText(dir.Checkpoint), StringComparison.Ordinal);
                first.Node.TradingRuntime.MarketDataService.Process(TestInstruments.Quote(first.Market, 98m, 100m, first.Node.TradingRuntime.Clock.Timestamp));
                Assert.Contains(stop.ClientOrderId.Value, File.ReadAllText(dir.Checkpoint), StringComparison.Ordinal);
                return stop.ClientOrderId;
            });
        }
        await using Rig restored = new(dir.Path);
        await restored.Start();
        Assert.Equal(held, await restored.Read(() => Assert.Single(restored.Node.TradingRuntime.Cache.OrdersEmulated()).ClientOrderId));
    }

    [Fact]
    public async Task Issue2981_A_fresh_quote_after_depth_clear_can_supply_a_recovery_close()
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
            var at = runtime.Clock.Timestamp.Add(TimeSpan.FromSeconds(1));
            var clear = at.Add(TimeSpan.FromSeconds(1));
            var later = clear.Add(TimeSpan.FromSeconds(1));
            runtime.MarketDataService.Process(TestInstruments.Quote(market, 96m, 97m, at));
            runtime.MarketDataService.Process(new OrderBookDepth(market.Id, [new BookLevel(market.MakePrice(98m), market.MakeQuantity(1m))],
                [new BookLevel(market.MakePrice(99m), market.MakeQuantity(1m))], RecordFlags.Snapshot, 1, at, at));
            runtime.MarketDataService.Process(new OrderBookDepth(market.Id, [], [], RecordFlags.Snapshot, 2, clear, clear));
            Assert.Null(restored.Venue.CleanupLiquidityVersion(market.Id));
            runtime.MarketDataService.Process(TestInstruments.Quote(market, 101m, 102m, later));
            Assert.Equal("quote", restored.Venue.CleanupLiquidityVersion(market.Id)!.Value.Source);
            restored.Node.Halt(cancelOrders: true, closePositions: true);
            Assert.True(restored.Venue.VerifyCleanup(true));
            var sale = Assert.Single(runtime.Cache.Orders(), o => o.Side == OrderSide.Sell);
            Assert.Equal(101m, Assert.Single(sale.Events.OfType<Bytex.Core.Model.Events.OrderFilled>()).LastPx.Value);
            return true;
        });
    }

    [Fact]
    public async Task Issue3002_A_market_registered_while_running_is_part_of_the_checkpoint_identity()
    {
        using TestDirectory dir = new();
        var eth = TestInstruments.Spot("FAKE", "ETHUSDT");
        await using (Rig original = new(dir.Path, halted: false))
        {
            await original.Start();
            await original.Read(() =>
            {
                var runtime = original.Node.TradingRuntime;
                runtime.MarketDataService.ProcessInstrument(eth);
                runtime.MarketDataService.Process(TestInstruments.Quote(eth, 50m, 51m, runtime.Clock.Timestamp));
                original.Strategy.Submit(original.Strategy.Orders.Limit(eth.Id, OrderSide.Buy, eth.MakeQuantity(1m), eth.MakePrice(40m)));
                Assert.Equal(eth.Id, Assert.Single(runtime.Cache.OrdersOpen()).MarketKey);
                return true;
            });
        }
        await using (Rig restored = new(dir.Path))
        {
            restored.Node.AddInstrument(eth);
            await restored.Start();
            Assert.Equal(eth.Id, await restored.Read(() => Assert.Single(restored.Node.TradingRuntime.Cache.OrdersOpen()).MarketKey));
        }
        await using Rig missing = new(dir.Path);
        await Assert.ThrowsAsync<InvalidDataException>(() => missing.Start());
    }

    [Theory]
    [InlineData("strike")]
    [InlineData("kind")]
    [InlineData("expiry")]
    [InlineData("underlying")]
    [InlineData("future-expiry")]
    public async Task Issue2883_Reused_market_id_cannot_restore_another_contract(string changed)
    {
        using TestDirectory dir = new();
        var config = DefaultConfig with { AccountType = AccountType.Margin };
        Instrument Contract(bool mutate)
        {
            InstrumentSpec spec = new()
            {
                Id = new MarketKey(new Symbol("CONTRACT"), new Venue("FAKE")),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Option,
                QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC,
                PricePrecision = 2, SizePrecision = 5, PriceIncrement = new Price(.01m, 2), SizeIncrement = new Quantity(.00001m, 5),
            };
            UnixNanos expiry = UnixNanos.FromSeconds(mutate && changed is "expiry" or "future-expiry" ? 2_100_000_000 : 2_000_000_000);
            if (changed == "future-expiry") { return new FuturesContract(spec, "BTC", default, expiry); }
            return new OptionContract(spec, mutate && changed == "underlying" ? "ETH" : "BTC",
                mutate && changed == "kind" ? OptionKind.Put : OptionKind.Call,
                new Price(mutate && changed == "strike" ? 120m : 110m, 2), default, expiry);
        }

        await using (Rig original = new(dir.Path, halted: false, config: config))
        {
            original.Node.AddInstrument(Contract(false));
            await original.Start();
            await original.Quote();
            await original.Read(() =>
            {
                original.Strategy.Submit(original.Strategy.Orders.Limit(original.Market.Id, OrderSide.Buy,
                    original.Market.MakeQuantity(1m), original.Market.MakePrice(10m)));
                return true;
            });
        }
        await using (Rig changedContract = new(dir.Path, config: config))
        {
            changedContract.Node.AddInstrument(Contract(true));
            await Assert.ThrowsAsync<InvalidDataException>(() => changedContract.Start());
            Assert.Empty(changedContract.Node.TradingRuntime.Cache.Orders());
        }
        await using Rig identical = new(dir.Path, config: config);
        identical.Node.AddInstrument(Contract(false));
        await identical.Start();
        Assert.Equal(1, await identical.Read(() => identical.Node.TradingRuntime.Cache.OrdersOpenCount()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3004_Dormant_trail_waits_for_activation_then_executes_after_a_pullback(bool restart)
    {
        using TestDirectory dir = new();
        async Task Drive(Rig rig)
        {
            await rig.Read(() =>
            {
                var runtime = rig.Node.TradingRuntime;
                var trailing = Assert.Single(runtime.Cache.OrdersOpen());
                var start = runtime.Clock.Timestamp;
                void Quote(int seconds, decimal bid) => runtime.MarketDataService.Process(
                    TestInstruments.Quote(rig.Market, bid, bid + .1m, start.Add(TimeSpan.FromSeconds(seconds))));
                Quote(1, 104m);
                Assert.Equal(OrderStatus.Accepted, trailing.Status);
                Assert.Null(trailing.TriggerPrice);
                Quote(2, 106m);
                Assert.Equal(105m, trailing.TriggerPrice!.Value.Value);
                Quote(3, 104.90m);
                Assert.Equal(OrderStatus.Filled, trailing.Status);
                Assert.Empty(runtime.Cache.PositionsOpen());
                return true;
            });
        }

        await using (Rig original = new(dir.Path, halted: false))
        {
            await original.Start();
            await original.Quote();
            await original.Read(() =>
            {
                original.Strategy.Submit(original.Strategy.Orders.Market(original.Market.Id, OrderSide.Buy, original.Market.MakeQuantity(1m)));
                original.Strategy.Submit(original.Strategy.Orders.TrailingStopMarket(original.Market.Id, OrderSide.Sell,
                    original.Market.MakeQuantity(1m), 1m, activationPrice: original.Market.MakePrice(105m)));
                Assert.Null(Assert.Single(original.Node.TradingRuntime.Cache.OrdersOpen()).TriggerPrice);
                return true;
            });
            if (!restart) { await Drive(original); return; }
        }
        await using Rig restored = new(dir.Path);
        await restored.Start();
        await restored.Read(() => { restored.Node.Resume(); return true; });
        await Drive(restored);
    }

    [Fact]
    public async Task Issue3004_Active_trail_with_missing_trigger_is_still_refused()
    {
        using TestDirectory dir = new();
        await using Rig rig = new(dir.Path, halted: false);
        await rig.Start();
        await rig.Read(() =>
        {
            var damaged = rig.Strategy.Orders.TrailingStopMarket(rig.Market.Id, OrderSide.Sell, rig.Market.MakeQuantity(1m), 1m);
            VenueOrderId venueId = new("legacy-active");
            var ts = rig.Node.TradingRuntime.Clock.Timestamp;
            damaged.Apply(new Bytex.Core.Model.Events.OrderAccepted(damaged.ModuleHostId, damaged.StrategyId, rig.Market.Id,
                damaged.ClientOrderId, venueId, rig.Venue.AccountId, Guid.NewGuid(), ts, ts));
            var error = Assert.Throws<ArgumentException>(() => rig.Venue.Exchange.RestoreOrder(damaged, venueId));
            Assert.Contains("trigger price", error.Message, StringComparison.OrdinalIgnoreCase);
            return true;
        });
    }

    [Fact]
    public async Task Issue2964_Build_without_start_leaves_the_account_unclaimed_but_checkpoint_loss_fails_closed()
    {
        using TestDirectory dir = new();
        await using (Rig preview = new(dir.Path)) { preview.Node.Build(); }
        await using (Rig first = new(dir.Path)) { await first.Start(); }
        File.Delete(dir.Checkpoint);
        await using Rig restart = new(dir.Path);
        await Assert.ThrowsAsync<InvalidDataException>(() => restart.Start());
    }

    [Fact]
    public async Task Issue3109_Flat_inverse_margin_collateral_is_not_unsold_spot_inventory()
    {
        using TestDirectory dir = new();
        PluginRegistry registry = new();
        registry.AddExecutionClientFactory(new SandboxExecutionClientFactory());
        var margin = DefaultConfig with { AccountType = AccountType.Margin, StartingBalances = ["1 BTC"] };
        await using var node = new TradingNode(new TradingNodeConfig
        {
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox, ModuleHostId = new ModuleHostId("PAPER-001") },
            ExecutionClients = [new ClientEntry("SANDBOX", "FAKE", margin)],
            Store = new NodeStoreConfig { Directory = dir.Path, SaveInterval = TimeSpan.Zero },
            StartHalted = true,
            HeartbeatInterval = TimeSpan.Zero,
        }, registry);
        node.AddInstrument(new CryptoPerpetual(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSD-PERP"), new Venue("FAKE")), RawSymbol = new Symbol("BTCUSD"),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap, IsInverse = true,
            BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD,
            PricePrecision = 2, PriceIncrement = new Price(.01m, 2), SizePrecision = 0, SizeIncrement = new Quantity(1m, 0),
        }));
        await node.StartAsync().WaitAsync(Timeout);
        var venue = Assert.IsType<SandboxExecutionClient>(Assert.Single(node.ExecutionClients));
        Assert.True(await node.Loop.InvokeAsync(() => venue.VerifyCleanup(true)).WaitAsync(Timeout));
        using TestDirectory cash = new();
        await using Rig spot = new(cash.Path, config: DefaultConfig with { StartingBalances = ["1 BTC"] });
        await spot.Start();
        Assert.False(await spot.Read(() => spot.Venue.VerifyCleanup(true)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue2881_Equal_time_bid_revision_can_close_the_remaining_half_but_a_repeat_cannot(bool matchBook)
    {
        using TestDirectory dir = new();
        var config = DefaultConfig with { MatchAgainstBook = matchBook };
        await using (Rig first = new(dir.Path, halted: false, config: config))
        {
            await first.Start();
            await first.Quote();
            await first.Read(() =>
            {
                first.Strategy.Submit(first.Strategy.Orders.Market(first.Market.Id, OrderSide.Buy, first.Market.MakeQuantity(1m)));
                return true;
            });
        }
        await using Rig restarted = new(dir.Path, config: config);
        restarted.Node.Build();
        restarted.Venue.RequireRecoveryCloseOnly();
        await restarted.Start();
        await restarted.Read(() =>
        {
            var runtime = restarted.Node.TradingRuntime;
            var at = runtime.Clock.Timestamp.Add(TimeSpan.FromSeconds(1));
            void Close(decimal bid, long sequence, decimal ask = 100m)
            {
                runtime.MarketDataService.Process(TestInstruments.Quote(restarted.Market, bid, ask, at)
                    with { BidSize = restarted.Market.MakeQuantity(.5m), CreatedTime = at.AddNanos(sequence) });
                restarted.Node.Halt(cancelOrders: true, closePositions: true);
            }
            Close(99m, 0);
            Assert.Equal(.5m, Assert.Single(runtime.Cache.PositionsOpen()).SignedQuantity);
            var first = restarted.Venue.CleanupLiquidityVersion(restarted.Market.Id);
            Close(99m, 1);
            Assert.Equal(first, restarted.Venue.CleanupLiquidityVersion(restarted.Market.Id));
            Assert.Equal(.5m, Assert.Single(runtime.Cache.PositionsOpen()).SignedQuantity);
            Close(99m, 2, ask: 101m);
            Assert.Equal(.5m, Assert.Single(runtime.Cache.PositionsOpen()).SignedQuantity);
            Close(98m, 3, ask: 101m);
            Assert.NotEqual(first, restarted.Venue.CleanupLiquidityVersion(restarted.Market.Id));
            Assert.True(restarted.Venue.VerifyCleanup(true));
            Assert.Empty(runtime.Cache.PositionsOpen());
            var exits = runtime.Cache.Orders().Where(o => o.Side == OrderSide.Sell).SelectMany(o => o.Events)
                .OfType<Bytex.Core.Model.Events.OrderFilled>().Select(e => e.LastPx.Value).Order();
            Assert.Equal([98m, 99m], exits);
            return true;
        });
    }
}
