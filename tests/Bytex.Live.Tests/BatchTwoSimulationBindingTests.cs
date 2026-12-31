using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.TradingRuntime;
using Bytex.Live.Tests.Support;
using Bytex.Persistence.Redis;

namespace Bytex.Live.Tests;

public sealed class BatchTwoSimulationBindingTests
{
    [Fact]
    public void Issue5115_DefaultCheckpointIdentityIsRejectedBeforeAStoreWrite()
    {
        var store = new MemoryRedisStore();
        using var db = new RedisCacheDatabase(new RedisCacheConfig { ModuleHostId = "TESTER-001" }, store);
        var state = new Dictionary<string, byte[]> { ["checkpoint"] = [42] };
        Assert.ThrowsAny<ArgumentException>(() => db.SaveRuntimeModuleState(default, state));
        Assert.ThrowsAny<ArgumentException>(() => db.LoadRuntimeModuleState(default));
        Assert.Empty(store.Keys);
        var module = new RuntimeModuleId("Process-001");
        db.SaveRuntimeModuleState(module, state);
        Assert.Equal(state["checkpoint"], db.LoadRuntimeModuleState(module)!["checkpoint"]);
    }

    [Fact]
    public async Task Issue5809_NodeUsesNestedLookbackAndHonorsAnExplicitOuterOverride()
    {
        foreach (bool outer in new[] { false, true })
        {
            var registry = new PluginRegistry();
            var factory = new FakeExecutionClientFactory(new Journal());
            registry.AddExecutionClientFactory(factory);
            var nested = TimeSpan.FromHours(6);
            var config = new TradingNodeConfig
            {
                TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Live,
                    OrderCoordinator = new OrderCoordinatorConfig { ReconciliationLookback = nested } },
                ExecutionClients = [new ClientEntry("FAKE", "EXEC", new FakeExecutionClientConfig())],
                HeartbeatInterval = TimeSpan.Zero,
            };
            if (outer) { config = config with { ReconciliationLookback = TimeSpan.FromDays(1) }; }
            var expected = outer ? TimeSpan.FromDays(1) : nested;
            await using var node = new TradingNode(config, registry);
            DateTimeOffset before = DateTimeOffset.UtcNow - expected;
            await node.StartAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var observed = Assert.Single(Assert.Single(factory.Created).Client.MassStatusSince);
            Assert.InRange(observed!.Value.ToDateTimeOffset(), before.AddSeconds(-1), DateTimeOffset.UtcNow - expected + TimeSpan.FromSeconds(1));
            await node.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
    }
}
