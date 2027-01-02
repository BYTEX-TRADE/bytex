using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Live.Persistence;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

public sealed class Review42StartupTests
{
    private sealed class Observer() : Strategy(new StrategyConfig { StrategyId = new StrategyId("REMEMBER-002") })
    {
        public int Loads { get; private set; }
        protected override void OnLoad(IDictionary<string, byte[]> state)
        {
            if (state["checkpoint"].Single() == 17) { Loads++; }
        }
    }

    private static TradingNode NewNode(string? directory, bool load, PluginRegistry registry)
    {
        registry.AddExecutionClientFactory(new SandboxExecutionClientFactory());
        TradingNode node = new(new TradingNodeConfig
        {
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Sandbox, ModuleHostId = new ModuleHostId("PAPER-003"), LoadState = load },
            DataClients = [new ClientEntry("FAKE", "FAKE-DATA", new FakeDataClientConfig())],
            ExecutionClients = [new ClientEntry("SANDBOX", "FAKE", new SandboxExecutionClientConfig
            {
                Venue = "FAKE", AccountType = AccountType.Cash, StartingBalances = ["987 USDT"], MatchAgainstBook = true,
            })],
            Store = directory is null ? null : new NodeStoreConfig { Directory = directory, SaveInterval = TimeSpan.Zero },
            HeartbeatInterval = TimeSpan.Zero,
        }, registry);
        node.AddInstrument(TestInstruments.BtcUsdt("FAKE"));
        return node;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3020_Strategy_loading_is_independent_of_Paper_account_reconciliation(bool load)
    {
        string directory = Directory.CreateTempSubdirectory("bytex-checkpoint-").FullName;
        try
        {
            PluginRegistry registry = new();
            registry.AddDataClientFactory(new FakeDataClientFactory(new Journal()));
            await using TradingNode node = NewNode(directory, load, registry);
            Observer probe = new();
            node.AddStrategy(probe);
            node.Store!.SaveState(probe.RuntimeModuleId, new Dictionary<string, byte[]> { ["checkpoint"] = [17] });
            await node.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
            await node.Loop.InvokeAsync(() =>
            {
                var venue = Assert.Single(node.ExecutionClients);
                Assert.Equal(987m, node.TradingRuntime.Cache.Account(venue.AccountId)!.Balances[Currencies.USDT].Total.Amount);
                Assert.Equal(load ? 1 : 0, probe.Loads);
            });
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class BookFeed : IDataClientFactory
    {
        public string Name => "FAKE";
        public Type ConfigType => typeof(FakeDataClientConfig);
        public int ConnectedThread { get; set; }
        public List<int> BookThreads { get; } = new();
        public IDataClient Create(ClientId clientId, DataClientConfig config, TradingRuntimeServices services)
            => new Feed(clientId, services, this);

        private sealed class Feed(ClientId id, TradingRuntimeServices services, BookFeed owner)
            : DataClientBase(id, new Venue("FAKE"), services)
        {
            public override Task ConnectAsync(CancellationToken ct)
            {
                owner.ConnectedThread = Environment.CurrentManagedThreadId;
                NotifyConnected();
                return Task.CompletedTask;
            }
            public override Task SubscribeAsync(SubscribeCommand command, CancellationToken ct)
            {
                if (command is SubscribeOrderBookDeltas) { owner.BookThreads.Add(Environment.CurrentManagedThreadId); }
                return Task.CompletedTask;
            }
            public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct) => Task.CompletedTask;
            public override Task RequestAsync(RequestCommand command, CancellationToken ct) => Task.CompletedTask;
            public override Task DisconnectAsync(CancellationToken ct)
            {
                NotifyDisconnected("done");
                return Task.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task Issue5890_Paper_connect_and_synchronous_book_subscription_share_the_runtime_thread()
    {
        PluginRegistry registry = new();
        BookFeed feed = new();
        registry.AddDataClientFactory(feed);
        await using TradingNode node = NewNode(null, true, registry);
        await node.StartAsync().WaitAsync(TimeSpan.FromSeconds(30));
        int runtimeThread = await node.Loop.InvokeAsync(() => Environment.CurrentManagedThreadId);
        Assert.Equal(runtimeThread, Assert.Single(feed.BookThreads));
        Assert.Equal(runtimeThread, feed.ConnectedThread);
    }
}
