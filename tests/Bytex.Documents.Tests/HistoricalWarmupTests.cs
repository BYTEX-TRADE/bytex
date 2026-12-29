using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Data;
using Bytex.Documents.Runtime;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class HistoricalWarmupTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bx-warmup-");
    private static UnixNanos At(int minute) => new(1_797_206_400_000_000_000L + minute * UnixNanos.NanosPerMinute);

    public void Dispose() => _root.Delete(recursive: true);

    // Keep references to the real strategies so we can inspect the primary frame after each run.
    private sealed class Documents : IStrategyProvider
    {
        private readonly DocumentStrategyProvider _provider = new();
        public List<DocumentStrategy> Created { get; } = [];
        public string Id => _provider.Id;
        public IReadOnlyList<StrategyDescriptor> Describe() => _provider.Describe();
        public ValidationResult Validate(StrategyDefinition definition) => _provider.Validate(definition);

        public Strategy Create(StrategyDefinition definition)
        {
            var strategy = Assert.IsType<DocumentStrategy>(_provider.Create(definition));
            Created.Add(strategy);
            return strategy;
        }
    }

    private static StrategyDefinition Definition(string strategyId)
    {
        const string document = """
            {
              "schemaVersion": "2.0", "id": "warmup-pair", "name": "Cross-series close",
              "instruments": [{ "ref": "asset", "marketKey": "bx-market:v2/SIM/BTCUSDT" }],
              "candleSeriesDefinitions": [
                { "ref": "first", "instrument": "asset", "step": 2, "aggregation": "minute", "priceType": "last", "source": "provider" },
                { "ref": "second", "instrument": "asset", "step": 3, "aggregation": "minute", "priceType": "last", "source": "provider" }
              ],
              "nodes": [
                { "id": "primary", "type": "data.bars", "params": { "candleSeries": "first" } },
                { "id": "other", "type": "data.bars", "params": { "candleSeries": "second" } },
                { "id": "higher", "type": "cond.compare", "params": { "op": "gt" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market",
                  "sizing": { "mode": "fixed", "value": 0.05 }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "primary:close", "to": "higher:a" },
                { "from": "other:close", "to": "higher:b" },
                { "from": "higher:out", "to": "buy:trigger" }
              ]
            }
            """;
        var payload = JsonSerializer.SerializeToElement(new
        {
            document = JsonSerializer.Deserialize<JsonElement>(document), strategyId, environment = "backtest", warmupBars = 1,
        });
        return new StrategyDefinition(DocumentStrategyProvider.ProviderId, strategyId, payload);
    }

    [Fact]
    public async Task Simultaneous_active_closes_follow_document_order_while_the_hash_follows_identity()
    {
        // The three-minute primary is declared first but sorts after the two-minute stream.
        // At minute six the primary must still see the secondary value from minute four.
        var source = Path.Combine(_root.FullName, "source");
        var snapshot = Path.Combine(_root.FullName, "pinned");
        var archive = new MarketArchive(source);
        var instrument = Fixtures.BtcUsdt();
        await archive.WriteInstrumentsAsync([instrument]);
        var primary = new CandleSeries(instrument.Id, new SamplingRule(3, SamplingMethod.Minute, PriceType.Last));
        var secondary = new CandleSeries(instrument.Id, new SamplingRule(2, SamplingMethod.Minute, PriceType.Last));
        Bar Close(CandleSeries series, int minute, int price)
        {
            var value = instrument.MakePrice(price);
            return new Bar(series, value, value, value, value, instrument.MakeQuantity(5), At(minute), At(minute + 1));
        }
        await archive.WriteBarsAsync([Close(secondary, 2, 201), Close(secondary, 4, 202), Close(secondary, 6, 99)]);
        await archive.WriteBarsAsync([Close(primary, 3, 100), Close(primary, 6, 150)]);
        var pin = await ArchiveSnapshot.CreateAsync(source, snapshot);
        BacktestDataConfig Stream(CandleSeries series) => new()
        {
            CatalogPath = snapshot, CatalogRevision = pin, DataKind = "bars", CandleSeries = series,
        };
        var strategy = Definition("Tied-001");
        var payload = System.Text.Json.Nodes.JsonNode.Parse(strategy.Payload.GetRawText())!;
        payload["document"]!["candleSeriesDefinitions"]![0]!["step"] = 3;
        payload["document"]!["candleSeriesDefinitions"]![1]!["step"] = 2;
        var run = new BacktestRunConfig
        {
            Start = At(0), End = At(6),
            Venues = [new BacktestVenueConfig { Venue = "SIM", AccountType = AccountType.Cash, StartingBalances = ["10000 USDT"] }],
            Data = [Stream(secondary), Stream(primary)],
            Strategies = [strategy with { Payload = JsonSerializer.SerializeToElement(payload) }],
        };
        var docs = new Documents();
        var registry = new PluginRegistry();
        registry.AddStrategyProvider(docs);
        var node = new BacktestNode(registry);
        var buffered = await node.RunHistoricalAsync(run);
        var chunked = await node.RunHistoricalAsync(run with { ChunkSize = 1, Data = run.Data.Reverse().ToArray() });
        Assert.Equal(5, buffered.Count);
        Assert.Equal(buffered.DataSha256, chunked.DataSha256);
        Assert.Equal(buffered.ConfigurationSha256, chunked.ConfigurationSha256);
        Assert.Empty(buffered.Result.Orders);
        Assert.Empty(chunked.Result.Orders);
        Assert.Equal(2, docs.Created.Count);
        foreach (var doc in docs.Created)
        {
            var frame = Assert.IsType<FrameSnapshot>(doc.LastFrame);
            Assert.Equal(At(6), frame.BarTs);
            Assert.Equal("150", frame.Values["primary:close"]);
            Assert.Equal("202", frame.Values["other:close"]);
        }
    }

    private async Task<BacktestRunConfig> Snapshot(string name, int boundary = 202, int ignored = 99, int future = 900)
    {
        var source = Path.Combine(_root.FullName, name, "source");
        var snapshot = Path.Combine(_root.FullName, name, "snapshot");
        var archive = new MarketArchive(source);
        var instrument = Fixtures.BtcUsdt();
        await archive.WriteInstrumentsAsync([instrument]);
        var primary = new CandleSeries(instrument.Id, new SamplingRule(2, SamplingMethod.Minute, PriceType.Last));
        var secondary = new CandleSeries(instrument.Id, new SamplingRule(3, SamplingMethod.Minute, PriceType.Last));
        Bar Close(CandleSeries series, int minute, int price)
        {
            var value = instrument.MakePrice(price);
            return new Bar(series, value, value, value, value, instrument.MakeQuantity(5), At(minute), At(minute + 1));
        }

        await archive.WriteBarsAsync([
            Close(primary, -10, ignored), Close(primary, -8, 100), Close(primary, -6, 101),
            Close(primary, -4, 102), Close(primary, -2, 103), Close(primary, 0, 104),
            Close(primary, 2, 105), Close(primary, 4, future)
        ]);
        await archive.WriteBarsAsync([
            Close(secondary, -9, 199), Close(secondary, -6, 200), Close(secondary, -3, 201),
            Close(secondary, 0, boundary), Close(secondary, 3, 1)
        ]);

        string pin = await ArchiveSnapshot.CreateAsync(source, snapshot);
        BacktestDataConfig Stream(CandleSeries series) => new()
        {
            CatalogPath = snapshot, CatalogRevision = pin, DataKind = "bars", CandleSeries = series, Start = At(-12),
        };
        return new BacktestRunConfig
        {
            Start = At(0), End = At(2),
            Venues = [new BacktestVenueConfig { Venue = "SIM", AccountType = AccountType.Cash, StartingBalances = ["10000 USDT"] }],
            Data = [Stream(secondary), Stream(primary)],
            Strategies = [Definition("Warm-001"), Definition("Warm-002")],
        };
    }

    // Independent wire oracle. The receipt orders equal-time rows by series identity, even
    // though the document must evaluate the primary last. Only open times appear on the wire.
    private static string Expected(int boundary = 202, bool warm = true)
    {
        var bytes = new StringBuilder("bytex-candles-v1\n");
        void Row(int step, int open, int price) => bytes.Append(FormattableString.Invariant(
            $"SIM|BTCUSDT|SPOT|USDT|{step * UnixNanos.NanosPerMinute}|LAST|BTC|{At(open).Value}|{price}|{price}|{price}|{price}|5\n"));
        if (warm)
        {
            Row(3, -9, 200);
            Row(2, -6, 102);
            Row(3, -6, 201);
            Row(2, -4, 103);
            Row(2, -2, 104);
            Row(3, -3, boundary);
        }

        Row(2, 0, 105);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bytes.ToString())));
    }

    private static async Task<(HistoricalRunResult Receipt, Documents Documents)> Replay(BacktestRunConfig run)
    {
        var documents = new Documents();
        var registry = new PluginRegistry();
        registry.AddStrategyProvider(documents);
        var receipt = await new BacktestNode(registry).RunHistoricalAsync(run);
        Assert.Equal(2, documents.Created.Count);
        Assert.Equal(1L, receipt.Result.Iterations);
        Assert.Empty(receipt.Result.Orders);
        Assert.Empty(receipt.Result.FaultedStrategies);
        return (receipt, documents);
    }

    [Fact]
    public async Task Tied_secondary_close_reaches_the_primary_frame_before_dispatch_and_counts_only_once()
    {
        var run = await Snapshot("window");
        var (receipt, documents) = await Replay(run);
        // Asking for one bar retains three convergence samples per series, shared by both strategies.
        Assert.Equal(6L, receipt.WarmupCount);
        Assert.Equal(7L, receipt.Count);
        Assert.Equal(Expected(), receipt.DataSha256);
        foreach (var strategy in documents.Created)
        {
            Assert.Equal(2, strategy.Warmup.Count);
            Assert.All(strategy.Warmup, state => Assert.Equal(3, state.FromHistory));
            var points = strategy.WarmupValues;
            Assert.Equal(new[] { At(-4).Value, At(-2).Value, At(0).Value }, points.Select(p => p.BarTs));
            Assert.Equal(new[] { "200", "201", "202" }, points.Select(p => p.Values["other:close"]));
            Assert.Equal("104", points[^1].Values["primary:close"]);
            var last = Assert.IsType<FrameSnapshot>(strategy.LastFrame);
            Assert.Equal(At(2), last.BarTs);
            Assert.Equal("105", last.Values["primary:close"]);
            Assert.Equal("202", last.Values["other:close"]);
            Assert.Equal("false", last.Values["higher:out"]);
            Assert.DoesNotContain(strategy.Decisions, e => e.NodeId == "buy");
            Assert.All(strategy.Decisions, e => Assert.InRange(e.EventTime.Value, At(0).Value, At(2).Value));
        }

        var (cold, unprimed) = await Replay(run with { Data = run.Data.Select(d => d with { Start = run.Start }).ToArray() });
        Assert.Equal(0L, cold.WarmupCount);
        Assert.Equal(1L, cold.Count);
        Assert.Equal(Expected(warm: false), cold.DataSha256);
        Assert.All(unprimed.Created, s => Assert.Empty(s.WarmupValues));
    }

    [Fact]
    public async Task Only_a_consumed_pre_roll_change_moves_the_digest()
    {
        var (original, _) = await Replay(await Snapshot("original"));
        var (trimmed, _) = await Replay(await Snapshot("trimmed", ignored: 700));
        var (future, _) = await Replay(await Snapshot("future", future: 999));
        var (changed, documents) = await Replay(await Snapshot("changed", boundary: 240));
        Assert.Equal(Expected(), original.DataSha256);
        Assert.Equal(original.DataSha256, trimmed.DataSha256);
        Assert.Equal(original.DataSha256, future.DataSha256);
        Assert.NotEqual(original.DataSha256, changed.DataSha256);
        Assert.Equal(Expected(240), changed.DataSha256);
        Assert.All(documents.Created, s => Assert.Equal("240", s.WarmupValues[^1].Values["other:close"]));
    }
}
