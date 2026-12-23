using System.Security.Cryptography;
using System.Text;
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
        await node.StartAsync().WaitAsync(_timeout);
        return new Rig(node, strategy, dataFactory.Created.Single().Client, instrument);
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
    public async Task Module_names_with_different_punctuation_keep_separate_state_after_restart()
    {
        NodeStoreConfig config = new() { Directory = _directory };
        RuntimeModuleId plain = new("Momentum_BTC-001");
        RuntimeModuleId colon = new("Momentum:BTC-001");
        RuntimeModuleId slash = new("Momentum/BTC-001");
        await using (NodeStore store = new(config))
        {
            store.SaveState(plain, new Dictionary<string, byte[]> { ["size"] = [1] });
            store.SaveState(colon, new Dictionary<string, byte[]> { ["size"] = [2] });
            store.SaveState(slash, new Dictionary<string, byte[]> { ["size"] = [3] });
        }

        await using NodeStore restored = new(config);
        Assert.Equal(new byte[] { 1 }, restored.LoadState(plain)!["size"]);
        Assert.Equal(new byte[] { 2 }, restored.LoadState(colon)!["size"]);
        Assert.Equal(new byte[] { 3 }, restored.LoadState(slash)!["size"]);
        Assert.Null(restored.LoadState(new RuntimeModuleId("Momentum+BTC-001")));
        Assert.True(File.Exists(Path.Combine(restored.StateDirectory, "Momentum_BTC-001.json")));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("node.", false)]
    public async Task Legacy_sanitized_state_needs_an_explicit_owner_before_load_or_save(string prefix, bool literal)
    {
        NodeStoreConfig config = new() { Directory = _directory };
        RuntimeModuleId plain = new(prefix + "Momentum_BTC-001");
        RuntimeModuleId colon = new(prefix + "Momentum:BTC-001");
        RuntimeModuleId slash = new(prefix + "Momentum/BTC-001");
        RuntimeModuleId confirmed = literal ? plain : colon;
        const string legacy = """{"size":"Ag=="}""";
        await using (NodeStore store = new(config))
        {
            string directory = prefix.Length == 0 ? store.StateDirectory : Path.Combine(store.StateDirectory, "modules");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, plain.Value + ".json");
            File.WriteAllText(path, legacy);
            foreach (var candidate in new[] { plain, colon, slash })
            {
                var error = Assert.Throws<InvalidDataException>(() => store.LoadState(candidate));
                Assert.Contains(path, error.Message);
                Assert.Contains(candidate.Value, error.Message);
                Assert.Throws<InvalidDataException>(() => store.SaveState(candidate, new Dictionary<string, byte[]>()));
                Assert.Equal(legacy, File.ReadAllText(path));
            }

            // Only an operator who knows the owner can move the original bytes to its exact path.
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(confirmed.Value)));
            string destination = Path.Combine(store.StateDirectory, "modules", $"id-{hash}.json");
            Assert.Contains(destination, Assert.Throws<InvalidDataException>(() => store.LoadState(confirmed)).Message);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(path, destination);
        }

        await using NodeStore restored = new(config);
        Assert.Equal(new byte[] { 2 }, restored.LoadState(confirmed)!["size"]);
        Assert.Null(restored.LoadState(literal ? colon : plain));
        Assert.Null(restored.LoadState(slash));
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
        protected override void OnStop() => CloseAllPositions(instrument.Id);
        protected override IDictionary<string, byte[]> OnSave() => failSave
            ? throw new ArgumentException("Cannot describe state.")
            : new Dictionary<string, byte[]> { ["ok"] = [1] };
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
}
