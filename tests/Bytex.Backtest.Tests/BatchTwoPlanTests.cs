using System.Reflection;
using System.Text.Json;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

public sealed class BatchTwoPlanTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bytex-plan-");
    private readonly Instrument _spot = TestInstruments.Spot();
    private BacktestDataConfig Quotes => new() { CatalogPath = _root.FullName, DataKind = "quotes", MarketKey = _spot.Id };
    private BacktestRunConfig Run => new()
    {
        Data = [Quotes], Venues = [new BacktestVenueConfig { Venue = "SIM", StartingBalances = ["10000 USDT"] }],
    };
    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("01")]
    [InlineData("+1")]
    public void Issue3182_ArrayAliasesCannotOverwriteTheSameSweepTarget(string alias)
    {
        var payload = JsonSerializer.SerializeToElement(new { thresholds = new[] { 1, 2, 3 } });
        var plan = new StrategyDefinition("test", "example", payload);
        BacktestBatchConfig Batch(string index) => new()
        {
            Run = Run with { Strategies = [plan] },
            Sweeps =
            [
                new BacktestSweep { Path = "thresholds.1", Values = ["5"] },
                new BacktestSweep { Path = "thresholds." + index, Values = ["9"] },
            ],
        };
        Assert.Single(BacktestBatchPlanner.Expand(Batch("2")));
        Assert.Throws<InvalidOperationException>(() => BacktestBatchPlanner.Expand(Batch(alias)));
    }

    [Fact]
    public async Task Issue4026_ConflictingCandleMarketIsDiagnosedBeforeCatalogResolution()
    {
        var foreignInstrument = TestInstruments.EthSpot(_spot.Venue);
        var foreign = foreignInstrument.Id;
        var archive = new MarketArchive(_root.FullName);
        await archive.WriteInstrumentsAsync([_spot, foreignInstrument]);
        await archive.WriteBarsAsync([Scripted.Bar(_spot, 100, 99, 101, 98, 100)]);
        var stream = Quotes with { DataKind = "bars", MarketKey = foreign, CandleSeries = Scripted.MinuteBars(_spot) };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new BacktestNode().BuildEngineAsync(Run with { Data = [stream] }));
        Assert.Contains(foreign.ToString(), error.Message);
        Assert.Contains(_spot.Id.ToString(), error.Message);
    }

    private sealed class TrackedStrategy : Strategy
    {
        public int Disposals { get; private set; }
        protected override void OnDispose() => Disposals++;
    }

    private sealed class Provider : IStrategyProvider
    {
        public TrackedStrategy Tracked { get; } = new();
        public int Calls { get; private set; }
        public string Id => "tracked";
        public IReadOnlyList<StrategyDescriptor> Describe() => [];
        public ValidationResult Validate(StrategyDefinition definition) => ValidationResult.Valid;
        public Strategy Create(StrategyDefinition definition)
        {
            Calls++;
            return definition.Name == "good" ? Tracked : throw new InvalidOperationException("later registration failed");
        }
        public StrategyDefinition Plan(string name) => new(Id, name, default);
    }

    [Fact]
    public async Task Issue4217_IncompleteEngineDisposesAnAlreadyRegisteredStrategy()
    {
        var provider = new Provider();
        var node = new BacktestNode();
        node.Registry.AddStrategyProvider(provider);
        var run = Run with { Data = [], Strategies = [provider.Plan("good"), provider.Plan("fail")] };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => node.BuildEngineAsync(run));
        Assert.Equal("later registration failed", error.Message);
        Assert.Equal(1, provider.Tracked.Disposals);
    }

    [Fact]
    public async Task Issue4770_ChunkedAndBufferedReadersBothIntersectTheRunEnd()
    {
        var archive = new MarketArchive(_root.FullName);
        await archive.WriteInstrumentsAsync([_spot]);
        await archive.WriteQuoteTicksAsync([Scripted.Quote(_spot, 100, 99, 101), Scripted.Quote(_spot, 200, 101, 103)]);
        var stream = Quotes with { End = Scripted.Ms(250) };
        var run = Run with { End = Scripted.Ms(150), Data = [stream] };
        using var buffered = await new BacktestNode().BuildEngineAsync(run);
        Assert.Equal(Scripted.Ms(100), Assert.Single(buffered.Data).CreatedTime);
        var reader = typeof(BacktestNode).GetMethod("StreamFor", BindingFlags.Static | BindingFlags.NonPublic)!;
        var items = (IAsyncEnumerable<IData>)reader.Invoke(null, [archive, stream, run with { ChunkSize = 1 }, CancellationToken.None])!;
        var times = new List<UnixNanos>();
        await foreach (var item in items) { times.Add(item.CreatedTime); }
        Assert.Equal(new[] { Scripted.Ms(100) }, times);
    }

    [Fact]
    public async Task Issue4798_InvalidBatchReportNameIsRejectedBeforeFirstStrategy()
    {
        var provider = new Provider();
        var node = new BacktestNode();
        node.Registry.AddStrategyProvider(provider);
        var run = Run with { Data = [], Strategies = [provider.Plan("good")], OutputDirectory = _root.FullName };
        await Assert.ThrowsAnyAsync<ArgumentException>(() => node.RunBatchAsync(new BacktestBatchConfig { Run = run, ReportName = "  " }));
        Assert.Equal(0, provider.Calls);
        Assert.Empty(_root.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task Issue5061_RunDirectoryNamesMustBeSingleNonemptyComponents()
    {
        var provider = new Provider();
        var node = new BacktestNode();
        node.Registry.AddStrategyProvider(provider);
        foreach (var name in new[] { " ", "group/day" })
        {
            var run = Run with { Data = [], Strategies = [provider.Plan("good")], OutputDirectory = _root.FullName,
                Engine = new BacktestEngineConfig { RunId = name } };
            await Assert.ThrowsAnyAsync<ArgumentException>(() => node.RunAsync(run));
        }
        Assert.Equal(0, provider.Calls);
        Assert.Empty(_root.EnumerateFileSystemInfos());
    }

    [Fact]
    public void Issue5067_StandaloneWriterAcceptsOneReportFilename()
    {
        var batch = new BacktestBatch { Runs = [] };
        Assert.ThrowsAny<ArgumentException>(() => ReportWriter.WriteBatch(batch, _root.FullName, "group/day"));
        ReportWriter.WriteBatch(batch, _root.FullName, "daily");
        Assert.Equal("daily.csv", Assert.Single(_root.EnumerateFiles()).Name);
    }

    [Fact]
    public void Issue4529_QuoteStreamsWithoutAnIdentityReceiveEachSweptMarket()
    {
        MarketKey[] markets = [_spot.Id, TestInstruments.EthSpot().Id];
        var batch = new BacktestBatchConfig { Instruments = markets, Run = Run with { Data = [Quotes with { MarketKey = null }] } };
        var rows = BacktestBatchPlanner.Expand(batch);
        Assert.Equal(markets, rows.Select(row => Assert.Single(row.Run.Data).MarketKey!.Value));
    }

    [Fact]
    public void Issue4586_HistoricalDepthRequiresPositiveExecutablePrices()
    {
        using var inputs = new HistoricalInputs(new Dictionary<MarketKey, Instrument> { [_spot.Id] = _spot });
        OrderBookDepth Book(decimal bid) => new(_spot.Id, [new(_spot.MakePrice(bid), _spot.MakeQuantity(1), 1)],
            [new(_spot.MakePrice(102), _spot.MakeQuantity(1), 1)], RecordFlags.Snapshot, 1, Scripted.Ms(100), Scripted.Ms(100));
        Assert.Single(inputs.Order([inputs.Normalize(Book(99))]));
        Assert.Throws<InvalidDataException>(() => inputs.Order([inputs.Normalize(Book(0))]));
    }

    [Fact]
    public async Task Issue4611_DisjointIndividuallyValidStreamsHaveNoTradingWindow()
    {
        string source = Path.Combine(_root.FullName, "source");
        string snapshot = Path.Combine(_root.FullName, "snapshot");
        var archive = new MarketArchive(source);
        await archive.WriteInstrumentsAsync([_spot]);
        await archive.WriteQuoteTicksAsync([Scripted.Quote(_spot, 150, 99, 101), Scripted.Quote(_spot, 350, 99, 101)]);
        string revision = await ArchiveSnapshot.CreateAsync(source, snapshot);
        var stream = Quotes with { CatalogPath = snapshot, CatalogRevision = revision, Start = Scripted.Ms(100), End = Scripted.Ms(200) };
        var other = stream with { Start = Scripted.Ms(300), End = Scripted.Ms(400) };
        var run = Run with { Data = [stream, other] };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new BacktestNode().RunHistoricalAsync(run));
        Assert.Contains("common", error.Message);
    }

    [Fact]
    public void Issue5063_CoverageRejectsBothWrongTypesAndDifferentCandleMarkets()
    {
        var series = Scripted.MinuteBars(_spot);
        var foreign = TestInstruments.EthSpot();
        var check = typeof(BacktestNode).GetMethod("CheckCoverage", BindingFlags.Static | BindingFlags.NonPublic)!;
        var time = UnixNanos.NanosPerMinute;
        Bar Candle(Instrument instrument) => Scripted.Bar(instrument, 100, 99, 101, 98, 100) with
        { EventTime = new UnixNanos(time), CreatedTime = new UnixNanos(time) };
        foreach (IData wrong in new IData[] { Scripted.Quote(_spot, 10, 99, 101), Candle(foreign) })
        {
            var failure = Assert.Throws<TargetInvocationException>(() => check.Invoke(null,
                [series, new UnixNanos(0), new UnixNanos(time), new IData[] { wrong }]));
            Assert.Contains("identity", Assert.IsType<InvalidDataException>(failure.InnerException).Message);
        }
        check.Invoke(null, [series, new UnixNanos(0), new UnixNanos(time), new IData[] { Candle(_spot) }]);
    }

    [Fact]
    public void Issue5053_CanonicalConfigurationRetainsCommaSeparatedText()
    {
        JsonElement Canonical(string setting)
        {
            var payload = JsonSerializer.SerializeToElement(new { document = new { }, parameterOverrides = new { setting } });
            var method = typeof(HistoricalConfiguration).GetMethod("DocumentSettings", BindingFlags.Static | BindingFlags.NonPublic)!;
            return ((JsonElement)method.Invoke(null, [payload])!).GetProperty("parameterOverrides").GetProperty("setting");
        }
        Assert.Equal("8,12", Canonical("8,12").GetString());
        Assert.Equal(8.12m, Canonical("8.120").GetDecimal());
    }
}
