using System.Reflection;
using System.Text.Json;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Live.Control;
using Bytex.Live.Persistence;
using Bytex.Live.Sandbox;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

public sealed partial class TradingNodeTests
{
    public sealed class BatchTwoHostTests
    {
        private sealed class Monitor(string id, double metric) : Strategy(new StrategyConfig { StrategyId = new StrategyId(id) }), IStrategyMonitorView
        {
            public object? MonitorView() => new { value = metric };
        }

        [Fact]
        public async Task Issue4271_ANonFiniteMonitorDoesNotHideHealthyStrategies()
        {
            Rig rig = new();
            await using var node = rig.Node();
            node.AddStrategy(new Monitor("Bad-001", double.NaN));
            node.AddStrategy(new Monitor("Good-002", 17.5));
            await using var server = new NodeControlServer("memory", node);
            var view = server.ViewPayload();
            var line = Record.Exception(() => ControlMessage.Of(ControlProtocol.View, view, 0).ToLine());
            Assert.Null(line);
            var strategies = ControlMessage.Of(ControlProtocol.View, view, 0).Payload!.Value.GetProperty("strategies").EnumerateArray().ToArray();
            Assert.Equal(17.5, Assert.Single(strategies, s => s.GetProperty("id").GetString() == "Good-002").GetProperty("document").GetProperty("value").GetDouble());
            Assert.True(Assert.Single(strategies, s => s.GetProperty("id").GetString() == "Bad-001").GetProperty("document").TryGetProperty("error", out _));
        }

        private static async Task<JsonElement[]> Exchange(TradingNode node, string reply, params ControlMessage[] requests)
        {
            await using NodeControlServer server = new("memory", node, TimeSpan.Zero);
            var serve = typeof(NodeControlServer).GetMethod("ServeAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Func<Stream, CancellationToken, Task>>(server);
            using Session stream = new(string.Concat(requests.Select(message => message.ToLine() + "\n")), reply, requests.Length);
            await serve(stream, CancellationToken.None).WaitAsync(_timeout);
            return stream.Output.Where(m => m.Type == reply).Select(m => m.Payload!.Value).ToArray();
        }

        [Theory]
        [InlineData("count")]
        [InlineData("reset")]
        [InlineData("period")]
        [InlineData("position")]
        public async Task Issue4655_AnInvalidLimitChangeLeavesTheLastGoodConfiguration(string cause)
        {
            Rig rig = new();
            await using var node = rig.Node();
            await node.StartAsync().WaitAsync(_timeout);
            var valid = new RiskLimits { MaxOpenPositions = 3 };
            var invalid = cause switch
            {
                "count" => new RiskLimits { MaxWorkingOrders = -1 },
                "reset" => new RiskLimits { LossReset = TimeSpan.FromMinutes(-1) },
                "period" => new RiskLimits { LossPeriod = TimeSpan.Zero },
                _ => new RiskLimits { MaxPositionBase = new Dictionary<string, decimal> { [rig.Instrument.Id.Value] = -2m } },
            };
            var replies = await Exchange(node, ControlProtocol.Status, ControlMessage.Of(ControlProtocol.CmdLimits, valid, 0),
                ControlMessage.Of(ControlProtocol.CmdLimits, invalid, 0), ControlMessage.Of(ControlProtocol.CmdStatus, null, 0));
            Assert.Equal(3, replies.Length);
            Assert.All(replies, reply => Assert.Equal(3, reply.GetProperty("limits").GetProperty("maxOpenPositions").GetInt32()));
            Assert.Equal(3, node.TradingRuntime.OrderPolicy.Limits.MaxOpenPositions);
        }

        [Theory]
        [InlineData(ControlProtocol.CmdStartStrategy)]
        [InlineData(ControlProtocol.CmdStopStrategy)]
        [InlineData(ControlProtocol.CmdRemoveStrategy)]
        public async Task Issue4922_WhitespaceCommandIsRefusedAndTheSameSessionCanListStrategies(string command)
        {
            Rig rig = new();
            await using var node = rig.Node();
            node.AddStrategy(new ProbeStrategy());
            await node.StartAsync().WaitAsync(_timeout);
            var replies = await Exchange(node, ControlProtocol.Strategies, ControlMessage.Of(command, new { id = "   " }, 0),
                ControlMessage.Of(ControlProtocol.CmdStrategies, null, 0));
            Assert.Equal(2, replies.Length);
            Assert.Contains(replies, r => !r.GetProperty("done").GetBoolean() && !string.IsNullOrEmpty(r.GetProperty("refused").GetString()));
            var listing = Assert.Single(replies, r => r.GetProperty("done").GetBoolean());
            Assert.Equal("Probe-001", Assert.Single(listing.GetProperty("strategies").EnumerateArray()).GetProperty("id").GetString());
        }

        private sealed class TemporaryDirectory : IDisposable
        {
            private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bytex-host-");
            internal string Path => _root.FullName;
            public void Dispose() => _root.Delete(recursive: true);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Issue4926_UnsafeStorageSettingsAreRejectedBeforeOpeningAJournal(bool blank)
        {
            using TemporaryDirectory temp = new();
            string path = blank ? "   " : Path.Combine(temp.Path, "unopened");
            var config = new NodeStoreConfig { Directory = path, JournalDays = blank ? 0 : -1 };
            await Assert.ThrowsAnyAsync<ArgumentException>(async () =>
            {
                await using var store = new NodeStore(config);
            });
            Assert.Empty(Directory.GetFileSystemEntries(temp.Path));
        }

        [Fact]
        public async Task Issue5807_JournalPartitionsFollowEventUtcEvenWhenFlushedLater()
        {
            using TemporaryDirectory temp = new();
            await using var store = new NodeStore(new NodeStoreConfig { Directory = temp.Path, JournalDays = 0 });
            var midnight = new DateTimeOffset(2020, 3, 1, 0, 0, 0, TimeSpan.Zero);
            var day = DateOnly.FromDateTime(midnight.UtcDateTime);
            var prior = day.AddDays(-1);
            store.Append(new JournalRecord(UnixNanos.FromDateTimeOffset(midnight).AddNanos(-1), "before"));
            store.Append(new JournalRecord(UnixNanos.FromDateTimeOffset(midnight), "after"));
            await store.FlushAsync();
            Assert.Equal("before", Assert.Single(store.Read(prior, prior)).Kind);
            Assert.Equal("after", Assert.Single(store.Read(day, day)).Kind);
            Assert.Equal(2, store.Read().Count());
        }

        [Fact]
        public async Task Issue4659_FailedRegistrationReleasesTheDurableLease()
        {
            using TemporaryDirectory temp = new();
            Rig rig = new();
            var config = Rig.Config() with { Store = new NodeStoreConfig { Directory = temp.Path } };
            await using var node = rig.Node(config);
            node.Build();
            var venue = new SandboxExecutionClientConfig { Venue = "FAKE", StartingBalances = ["10000 USDT"] };
            var id = new ClientId("FAKE-EXEC");
            SandboxExecutionClient rejected = new(id, venue, node.TradingRuntime.Services);
            try
            {
                Assert.Throws<InvalidOperationException>(() => node.AddExecutionClient(rejected));
                await using var retry = rig.Node(config with { ExecutionClients = [], DataClients = [] });
                SandboxExecutionClient accepted = new(id, venue, retry.TradingRuntime.Services);
                Assert.Null(Record.Exception(() => retry.AddExecutionClient(accepted)));
                Assert.Same(accepted, Assert.Single(retry.ExecutionClients));
            }
            finally
            {
                rejected.Dispose();
            }
        }

        [Theory]
        [InlineData("reconcile")]
        [InlineData("lookback")]
        [InlineData("heartbeat")]
        [InlineData("timeout")]
        public async Task Issue5085_NodeTimingSettingsAreCheckedBeforeAllocation(string setting)
        {
            var bad = TimeSpan.FromSeconds(-3);
            var config = setting switch
            {
                "reconcile" => new TradingNodeConfig { ReconciliationInterval = bad },
                "lookback" => new TradingNodeConfig { ReconciliationLookback = bad },
                "heartbeat" => new TradingNodeConfig { HeartbeatInterval = bad },
                _ => new TradingNodeConfig { ConnectionTimeout = bad },
            };
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => { await using var invalid = new TradingNode(config); });
            await using var valid = new TradingNode(new TradingNodeConfig { ReconciliationInterval = TimeSpan.Zero, ConnectionTimeout = Timeout.InfiniteTimeSpan });
            valid.Build();
        }

        [Fact]
        public async Task Issue5188_FailedBuildRemovesOnlyRegistrationsFromTheFailedAttempt()
        {
            Rig rig = new();
            var config = Rig.Config();
            var exec = config.ExecutionClients.Single();
            var mutable = new List<ClientEntry> { exec, exec with { Factory = "MISSING" } };
            await using var node = rig.Node(config with { ExecutionClients = mutable });
            var original = new ProbeStrategy();
            node.AddStrategy(original);
            Assert.Throws<InvalidOperationException>(node.Build);
            Assert.Empty(node.ExecutionClients);
            Assert.Empty(node.DataClients);
            mutable.RemoveAt(1);
            node.Build();
            node.Build();
            Assert.Single(node.DataClients);
            Assert.Single(node.ExecutionClients);
            Assert.Same(original, Assert.Single(node.TradingRuntime.ModuleHost.Strategies));
            Assert.Single(node.TradingRuntime.OrderCoordinator.RegisteredClients);
        }

        [Theory]
        [InlineData("dataClients")]
        [InlineData("executionClients")]
        [InlineData("displayPriceInstruments")]
        public async Task Issue5222_NullConfigurationCollectionsHaveAConfigurationDiagnostic(string key)
        {
            string json = "{\"" + key + "\":null}";
            var config = JsonSerializer.Deserialize<TradingNodeConfig>(json, BytexJson.Strict)!;
            var error = await Assert.ThrowsAnyAsync<ArgumentException>(async () =>
            {
                await using var node = new TradingNode(config);
                node.Build();
            });
            Assert.Contains("lists", error.Message);
        }
    }
}
