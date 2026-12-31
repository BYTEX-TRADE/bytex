using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Plugins;
using Bytex.Live.Persistence;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

// Why: a live node kept everything in memory, so stopping it threw away the evidence of what it had done and the state
// its strategies were in. These tests run a node over a directory, stop it, and check that the journal is on disk and
// that a node started again over the same directory picks its strategy's state up.
public sealed class NodeStoreTests : IDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bytex-store-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record Rig(TradingNode Node, CountingStrategy Strategy, FakeDataClient Data, Instrument Instrument) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Node.DisposeAsync();
    }

    private async Task<Rig> StartAsync(bool restoreState = true, string moduleHost = "TESTER-001", bool addStopStrategy = false, bool failSave = false)
    {
        Journal journal = new();
        PluginRegistry registry = new();
        FakeDataClientFactory dataFactory = new(journal);
        FakeExecutionClientFactory execFactory = new(journal) { Configure = exec => exec.MarketFillPrice = 50_000m };
        registry.AddDataClientFactory(dataFactory);
        registry.AddExecutionClientFactory(execFactory);
        Instrument instrument = TestInstruments.BtcUsdt("FAKE");

        TradingNode node = new(new TradingNodeConfig
        {
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Live, ModuleHostId = new ModuleHostId(moduleHost) },
            DataClients = [new ClientEntry("FAKE", "FAKE-DATA", new FakeDataClientConfig())],
            ExecutionClients = [new ClientEntry("FAKE", "FAKE-EXEC", new FakeExecutionClientConfig())],
            HeartbeatInterval = TimeSpan.Zero,
            Store = new NodeStoreConfig { Directory = _directory, RestoreState = restoreState },
        }, registry);
        node.AddInstrument(instrument);
        CountingStrategy strategy = new(instrument.Id);
        if (addStopStrategy) { node.AddStrategy(new StopStrategy(instrument, failSave)); }
        node.AddStrategy(strategy);
        try
        {
            await node.StartAsync().WaitAsync(_timeout);
            return new Rig(node, strategy, dataFactory.Created.Single().Client, instrument);
        }
        catch
        {
            await node.DisposeAsync();
            throw;
        }
    }

    // One quote for the strategy to count, and one order that fills, so the journal has a log line, an order event, a
    // position event and an account event in it.
    private static async Task TradeAsync(Rig rig)
    {
        rig.Data.Emit(TestInstruments.Quote(rig.Instrument, 49_999m, 50_001m, rig.Node.TradingRuntime.Clock.Timestamp));
        await rig.Strategy.FirstQuote.Task.WaitAsync(_timeout);

        await rig.Node.Loop.InvokeAsync(() =>
        {
            MarketOrder order = rig.Strategy.Orders.Market(rig.Instrument.Id, OrderSide.Buy, rig.Instrument.MakeQuantity(0.01m));
            rig.Strategy.Submit(order);
        }).WaitAsync(_timeout);

        DateTime deadline = DateTime.UtcNow + _timeout;
        while (DateTime.UtcNow < deadline
            && await rig.Node.Loop.InvokeAsync(() => rig.Node.TradingRuntime.Cache.PositionsOpen(marketKey: rig.Instrument.Id).Count).WaitAsync(_timeout) == 0)
        {
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task What_a_node_logged_and_every_order_and_position_event_is_on_disk_after_it_stops()
    {
        await using (Rig rig = await StartAsync())
        {
            await TradeAsync(rig);
            await rig.Node.StopAsync().WaitAsync(_timeout);
        }

        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        List<JournalRecord> records = store.Read().ToList();

        Assert.Contains(records, r => r.Kind == "log" && r.Message!.Contains("Starting trading node TESTER-001", StringComparison.Ordinal));
        Assert.Contains(records, r => r.Kind == "log" && r.Message!.Contains("stopped", StringComparison.Ordinal));
        Assert.Contains(records, r => r.Kind == "orderEvent" && r.Source == "OrderFilled" && r.Payload!.Value.GetProperty("lastPx").GetString() == "50000.00");
        Assert.Contains(records, r => r.Kind == "positionEvent" && r.Source == "PositionOpened");
        Assert.All(records, r => Assert.True(r.Ts.Value > 0));
        Assert.Equal(0, store.Dropped);
        Assert.True(File.Exists(Path.Combine(store.StateDirectory, "Counter-001.json")));

        // The stop itself is in the journal, which means nothing was left in the queue when the node reported it had
        // stopped: a journal that loses its tail cannot say what a node did last.
        Assert.Equal("log", records[^1].Kind);
    }

    [Fact]
    public async Task A_node_started_again_over_the_same_directory_reads_its_strategys_state_back()
    {
        await using (Rig first = await StartAsync())
        {
            await TradeAsync(first);
            Assert.Equal(1, first.Strategy.Seen);
            await first.Node.StopAsync().WaitAsync(_timeout);
        }

        await using Rig second = await StartAsync();

        // The count came back with the state, and the strategy said so on the way up, into the journal of the second run.
        Assert.Equal(1, second.Strategy.Seen);
        await second.Node.StopAsync().WaitAsync(_timeout);
        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        Assert.Contains(store.Read(), r => r.Kind == "log" && r.Message!.Contains("started with 1 quotes behind it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_restoreState_off_the_journal_is_still_written_and_the_strategy_starts_fresh()
    {
        await using (Rig first = await StartAsync())
        {
            await TradeAsync(first);
            await first.Node.StopAsync().WaitAsync(_timeout);
        }

        await using Rig second = await StartAsync(restoreState: false, moduleHost: "TESTER-002");
        await second.Node.StopAsync().WaitAsync(_timeout);

        Assert.Equal(0, second.Strategy.Seen);
        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        Assert.Contains(store.Read(), r => r.Kind == "log" && r.Message!.Contains("Starting trading node TESTER-002", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_journal_of_the_first_run_is_still_there_after_the_second_one_and_both_runs_are_in_it()
    {
        await using (Rig first = await StartAsync())
        {
            await TradeAsync(first);
            await first.Node.StopAsync().WaitAsync(_timeout);
        }

        await using (Rig second = await StartAsync())
        {
            await second.Node.StopAsync().WaitAsync(_timeout);
        }

        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        List<JournalRecord> records = store.Read().ToList();

        Assert.Equal(2, records.Count(r => r.Kind == "log" && r.Message!.Contains("Starting trading node", StringComparison.Ordinal)));
        Assert.Contains(records, r => r.Kind == "orderEvent" && r.Source == "OrderFilled");
        Assert.Empty(store.Read(from: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1)));
    }

    [Fact]
    public async Task A_node_without_a_store_keeps_nothing_and_writes_nowhere()
    {
        PluginRegistry registry = new();
        registry.AddDataClientFactory(new FakeDataClientFactory(new Journal()));
        await using TradingNode node = new(new TradingNodeConfig
        {
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Live, ModuleHostId = new ModuleHostId("TESTER-003") },
            DataClients = [new ClientEntry("FAKE", "FAKE-DATA", new FakeDataClientConfig())],
            HeartbeatInterval = TimeSpan.Zero,
        }, registry);

        Assert.Null(node.Store);
        Assert.False(Directory.Exists(_directory));
    }

    [Theory]
    [InlineData("node.clock", true)]
    [InlineData("node.clock", false)]
    [InlineData("NODE.Clock", true)]
    [InlineData("NODE.Clock", false)]
    public async Task Module_names_and_clock_state_never_alias_across_restarts(string name, bool componentFirst)
    {
        RuntimeModuleId id = new(name);
        NodeStoreConfig config = new() { Directory = _directory };
        const string clock = "[{\"timer\":\"next\"}]";
        await using (NodeStore store = new(config))
        {
            if (componentFirst) { store.SaveComponentState("clock", clock); }
            store.SaveState(id, new Dictionary<string, byte[]> { ["module"] = [5, 6] });
            if (!componentFirst) { store.SaveComponentState("clock", clock); }
        }
        await using NodeStore restored = new(config);
        Assert.Equal(clock, restored.LoadComponentState("clock"));
        Assert.Equal(new byte[] { 5, 6 }, restored.LoadState(id)!["module"]);
        Assert.True(File.Exists(Path.Combine(restored.StateDirectory, "node.clock.json")));
    }

    [Fact]
    public async Task A_module_cannot_read_the_reserved_legacy_component_path()
    {
        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        File.WriteAllText(Path.Combine(store.StateDirectory, "node.clock.json"), "{\"key\":\"AQ==\"}");
        Assert.Null(store.LoadState(new RuntimeModuleId("node.clock")));
        Assert.Equal("{\"key\":\"AQ==\"}", store.LoadComponentState("clock"));
    }

    private sealed class StopStrategy(Instrument instrument, bool failSave)
        : Core.Trading.Strategy(new Core.Trading.StrategyConfig { StrategyId = new StrategyId("Stop-001") })
    {
        protected override void OnStart() => SubmitOrder(OrderFactory.Market(instrument.Id, OrderSide.Buy, instrument.MakeQuantity(.01m)));
        private bool _stopped;
        protected override void OnStop()
        {
            _stopped = true;
            CloseAllPositions(instrument.Id);
        }
        protected override IDictionary<string, byte[]> OnSave() => failSave
            ? throw new ArgumentException("Cannot describe state.")
            : new Dictionary<string, byte[]>
            {
                ["ok"] = [1],
                ["stopped"] = BitConverter.GetBytes(_stopped),
                ["positions"] = BitConverter.GetBytes(Cache.PositionsOpenCount()),
            };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Shutdown_journals_the_closing_trade_even_if_a_strategy_cannot_save(bool failSave)
    {
        await using Rig rig = await StartAsync(addStopStrategy: true, failSave: failSave);
        await rig.Node.Loop.InvokeAsync(() => { }).WaitAsync(_timeout);
        Assert.Single(rig.Node.TradingRuntime.Cache.PositionsOpen());
        await rig.Node.StopAsync().WaitAsync(_timeout);
        Assert.False(rig.Node.IsRunning);
        Assert.False(rig.Data.IsConnected);
        Assert.All(rig.Node.ExecutionClients, c => Assert.False(c.IsConnected));
        Assert.Empty(rig.Node.TradingRuntime.Cache.PositionsOpen());
        var records = rig.Node.Store!.Read().ToArray();
        Assert.Equal(2, records.Count(r => r.Source == "OrderFilled"));
        Assert.Single(records, r => r.Source == "PositionClosed");
        Assert.True(File.Exists(Path.Combine(rig.Node.Store.StateDirectory, "Counter-001.json")));
    }

    [Fact]
    public async Task Issue5190_Multiple_disposal_calls_preserve_one_journal_entry()
    {
        var store = new NodeStore(new NodeStoreConfig { Directory = _directory, JournalDays = 0 });
        store.Append(new JournalRecord(new Bytex.Core.Model.Primitives.UnixNanos(1), "first"));
        await store.DisposeAsync();
        await store.DisposeAsync();
        Assert.Equal("first", Assert.Single(store.Read()).Kind);
        Assert.Equal(0, store.Dropped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5192_Flush_validates_duration_without_adding_it_to_a_date(bool negative)
    {
        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        await store.FlushAsync();
        if (negative)
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.FlushAsync(TimeSpan.FromTicks(-1)));
        }
        else
        {
            await store.FlushAsync(TimeSpan.MaxValue).WaitAsync(_timeout);
            await store.FlushAsync(TimeSpan.Zero).WaitAsync(_timeout);
        }
    }

    [Fact]
    public async Task Issue5403_Unbounded_retention_and_an_absent_journal_are_safe()
    {
        var config = new NodeStoreConfig { Directory = _directory, JournalDays = int.MaxValue };
        await using (NodeStore original = new(config))
        {
            original.Append(new JournalRecord(new Bytex.Core.Model.Primitives.UnixNanos(1), "preserve"));
        }
        await using NodeStore reopened = new(config);
        Assert.Equal("preserve", Assert.Single(reopened.Read()).Kind);
        string moved = Path.Combine(_directory, "retained");
        Directory.Move(reopened.JournalDirectory, moved);
        Assert.Empty(reopened.Read());
        Assert.False(Directory.Exists(reopened.JournalDirectory));
        Directory.Move(moved, reopened.JournalDirectory);
        Assert.Equal("preserve", Assert.Single(reopened.Read()).Kind);
    }

    [Fact]
    public async Task Issue3024_Distinct_module_ids_do_not_share_a_sanitized_checkpoint()
    {
        NodeStoreConfig config = new() { Directory = _directory };
        string[] names = ["Momentum_BTC", "Momentum:BTC", "Momentum/BTC"];
        await using (NodeStore store = new(config))
        {
            for (byte i = 0; i < names.Length; i++)
            {
                store.SaveState(new RuntimeModuleId(names[i]), new Dictionary<string, byte[]> { ["value"] = [i] });
            }
        }

        await using NodeStore restored = new(config);
        for (byte i = 0; i < names.Length; i++)
        {
            Assert.Equal(i, Assert.Single(restored.LoadState(new RuntimeModuleId(names[i]))!["value"]));
        }
        Assert.Null(restored.LoadState(new RuntimeModuleId("Momentum?BTC")));
    }

    [Fact]
    public async Task Issue3180_A_corrupt_timestamp_does_not_hide_a_valid_journal_tail()
    {
        using CapturingLoggerFactory logs = new();
        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory }, logs);
        string path = Path.Combine(store.JournalDirectory, "2026-03-01.jsonl");
        File.WriteAllLines(path, [
            """{"ts":1,"kind":"first"}""",
            """{"ts":"broken","kind":"damaged"}""",
            """{"ts":3,"kind":"last"}""",
        ]);
        Assert.Equal(["first", "last"], store.Read().Select(r => r.Kind));
        Assert.Equal(3, File.ReadAllLines(path).Length);
        string warning = await logs.WaitForAsync("Skipping invalid journal record 2", _timeout);
        Assert.Contains("2026-03-01.jsonl", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Issue3285_A_null_encoded_value_is_reported_as_corrupt_and_blocks_unverified_restore()
    {
        const string broken = """{"seen":null}""";
        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        string path = Path.Combine(store.StateDirectory, "Counter-001.json");
        File.WriteAllText(path, broken);
        Assert.Throws<InvalidDataException>(() => store.LoadState(new RuntimeModuleId("Counter-001")));
        await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync());
        Assert.Equal(broken, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Issue3198_Final_file_matches_stop_callback_and_the_journaled_exit(bool reject, bool late)
    {
        int expectedPositions = reject ? 1 : 0;
        await using (Rig first = await StartAsync(addStopStrategy: true))
        {
            var client = Assert.IsType<FakeExecutionClient>(Assert.Single(first.Node.ExecutionClients));
            client.RejectReduction = reject;
            client.FillReductionAtDisconnect = late;
            await first.Node.Loop.InvokeAsync(() => { }).WaitAsync(_timeout);
            Assert.Single(first.Node.TradingRuntime.Cache.PositionsOpen());
            await first.Node.StopAsync().WaitAsync(_timeout);
            Assert.Equal(expectedPositions, first.Node.TradingRuntime.Cache.PositionsOpenCount());
            var cache = first.Node.TradingRuntime.Cache.LoadRuntimeModuleState(new RuntimeModuleId("Stop-001"))!;
            Assert.Equal(expectedPositions, BitConverter.ToInt32(cache["positions"]));
        }
        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        Assert.Equal(reject ? 1 : 2, store.Read().Count(r => r.Source == "OrderFilled"));
        if (reject) { Assert.Contains(store.Read(), r => r.Source == "OrderRejected"); }
        var saved = store.LoadState(new RuntimeModuleId("Stop-001"))!;
        Assert.True(BitConverter.ToBoolean(saved["stopped"]));
        Assert.Equal(expectedPositions, BitConverter.ToInt32(saved["positions"]));
    }

    [Fact]
    public async Task Issue3024_An_ambiguous_legacy_checkpoint_cannot_be_claimed_by_an_alias()
    {
        await using NodeStore store = new(new NodeStoreConfig { Directory = _directory });
        string path = Path.Combine(store.StateDirectory, "Momentum_BTC.json");
        File.WriteAllText(path, """{"owned":"AA=="}""");
        Assert.Throws<InvalidDataException>(() => store.LoadState(new RuntimeModuleId("Momentum/BTC")));
        Assert.Equal("""{"owned":"AA=="}""", File.ReadAllText(path));
    }

    [Fact]
    public async Task Issue2460_Opening_balances_are_journaled_even_before_all_venues_connect()
    {
        await using var node = new TradingNode(new TradingNodeConfig
        {
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Live, ModuleHostId = new ModuleHostId("TESTER-001") },
            Store = new NodeStoreConfig { Directory = _directory, SaveInterval = TimeSpan.Zero },
            HeartbeatInterval = TimeSpan.Zero,
        }, new PluginRegistry());
        foreach (var name in new[] { "FIRST", "SECOND" })
        {
            node.AddExecutionClient(new FakeExecutionClient(new ClientId(name), new Venue(name), node.TradingRuntime.Services, new Journal()));
        }
        await node.StartAsync().WaitAsync(_timeout);
        var accounts = await node.Loop.InvokeAsync(() => node.TradingRuntime.Cache.Accounts()
            .Select(a => a.Id.Value).Order().ToArray()).WaitAsync(_timeout);
        Assert.Equal(["FIRST-001", "SECOND-001"], accounts);
        await node.Store!.FlushAsync(_timeout);
        var records = node.Store.Read().Where(r => r.Kind == "accountEvent").ToArray();
        foreach (var id in accounts)
        {
            var opening = Assert.Single(records, r => r.Payload!.Value.GetRawText().Contains(id, StringComparison.Ordinal));
            Assert.Contains("1000000", opening.Payload!.Value.GetRawText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Issue2462_Late_logger_drops_after_shutdown_without_losing_the_previous_record()
    {
        var store = new NodeStore(new NodeStoreConfig { Directory = _directory });
        using var factory = new JournalLoggerFactory(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            store, () => Bytex.Core.Model.Primitives.UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow));
        var logger = factory.CreateLogger("late");
        void Write(string text) => logger.Log(Microsoft.Extensions.Logging.LogLevel.Warning, default, text, null, (s, _) => s);
        Write("before");
        await store.DisposeAsync();
        await Task.Run(() => Write("after"));
        Assert.Equal("before", Assert.Single(store.Read()).Message);
    }
}
