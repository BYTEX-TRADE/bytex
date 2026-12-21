using System.Text.Json;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

// Why: the node is the configuration-driven entry point used by the CLI. It must load instruments and data from a
// catalog, build strategies through the plugin registry, and give the same answer as a hand-assembled engine.
// The catalog lives in a temporary directory that every test removes again.
public sealed class BacktestNodeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bytex-node-tests-" + Guid.NewGuid().ToString("N"));
    private readonly CurrencyPair _spot = TestInstruments.Spot();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string CatalogPath => Path.Combine(_root, "catalog");

    private async Task WriteGoldenCatalogAsync()
    {
        MarketArchive catalog = new(CatalogPath);
        await catalog.WriteInstrumentsAsync([_spot]);
        await catalog.WriteBarsAsync(GoldenEmaCrossBacktestTests.Bars(_spot));
    }

    [Fact]
    public async Task Venue_module_factories_registered_as_plugins_are_available_during_build()
    {
        await WriteGoldenCatalogAsync();
        var run = GoldenRun("plugin");
        run = run with { Venues = [run.Venues.Single() with { Modules = [new SimulationModuleConfig { Name = "testCharge" }] }] };
        var node = NodeWithEmaProvider();
        node.Registry.AddPlugin(new TestCharge());
        var result = await node.RunAsync(run);
        Assert.NotEmpty(result.ModuleCharges);
        Assert.All(result.ModuleCharges, charge => Assert.Equal("testCharge", charge.Module));
    }

    private sealed class TestCharge : IPlugin, ISimulationModuleFactory, ISimulationModule
    {
        public string Id => Name;
        public string Version => "1.0";
        public string Name => "testCharge";
        public IReadOnlyList<string> Names => [Name];
        public void Register(IPluginRegistry registry) { }
        public ISimulationModule Create(string name, IReadOnlyDictionary<string, string> parameters) => new TestCharge();
        public void OnTime(UnixNanos now, ISimulatedVenueState venue) =>
            venue.Charge(Name, new Money(-1m, Currencies.USDT), "test debit", now);
    }

    [Fact]
    public async Task Every_chunk_matches_the_buffered_fill_clock_and_shutdown()
    {
        await WriteGoldenCatalogAsync();
        var candles = GoldenEmaCrossBacktestTests.Bars(_spot);
        var end = candles[^1].CreatedTime.AddNanos(1_000_000_000);
        var run = GoldenRun("bounded", end: end);
        BacktestResult whole = await NodeWithEmaProvider().RunAsync(run);
        BacktestResult streamed = await NodeWithEmaProvider().RunAsync(run with { ChunkSize = 1 });
        Assert.Equal(end, streamed.BacktestEnd);
        Assert.Equal(end, streamed.Fills[^1].EventTime);
        Assert.Equal(0, streamed.Trades.OpenPositions);
        Assert.Equal(whole.Fills.Select(f => (f.EventTime, f.LastPx, f.LastQty)),
            streamed.Fills.Select(f => (f.EventTime, f.LastPx, f.LastQty)));
        Assert.Equal(whole.EquityCurves[Currencies.USDT], streamed.EquityCurves[Currencies.USDT]);
    }

    private static BacktestNode NodeWithEmaProvider()
    {
        PluginRegistry registry = new();
        registry.AddStrategyProvider(new EmaCrossProvider());
        return new BacktestNode(registry);
    }

    private BacktestRunConfig GoldenRun(string runId, decimal tradeSize = 2m, UnixNanos? end = null, string? outputDirectory = null) => new()
    {
        Engine = new BacktestEngineConfig { RunId = runId },
        Venues = [new BacktestVenueConfig { Venue = "SIM", StartingBalances = ["10000 USDT"] }],
        Data = [new BacktestDataConfig { CatalogPath = CatalogPath, DataKind = "bars", CandleSeries = Scripted.MinuteBars(_spot) }],
        Strategies = [EmaCrossProvider.Definition(_spot.Id, Scripted.MinuteBars(_spot), tradeSize)],
        End = end,
        OutputDirectory = outputDirectory,
    };

    [Theory]
    [InlineData(1, 2)]
    [InlineData(50_000, 8334)]
    public async Task Chunked_depth_replay_keeps_entire_timestamp_groups_and_matches_the_buffered_run(int chunk, int perBar)
    {
        await WriteGoldenCatalogAsync();
        MarketArchive archive = new(CatalogPath);
        var candles = GoldenEmaCrossBacktestTests.Bars(_spot);
        ulong sequence = 0;
        foreach (var bar in candles)
        {
            var time = bar.CreatedTime;
            await archive.WriteOrderBookDepthAsync(Enumerable.Range(0, perBar).Select(i =>
                new OrderBookDepth(_spot.Id,
                    [new BookLevel(new Price(bar.Close.Value - 0.01m, 2), new Quantity(5m, 3))],
                    [new BookLevel(new Price(bar.Close.Value + 0.01m, 2), new Quantity(5m, 3))],
                    RecordFlags.Snapshot, ++sequence, time, time)));
        }

        string snapshot = Path.Combine(_root, "frozen");
        string revision = await ArchiveSnapshot.CreateAsync(CatalogPath, snapshot);
        var config = GoldenRun("depth", end: candles[^1].CreatedTime);
        var run = config with
        {
            Start = candles[0].CreatedTime,
            Venues = [config.Venues.Single() with { LiveBook = true }],
            Data = [
                config.Data.Single() with { CatalogPath = snapshot, CatalogRevision = revision },
                new BacktestDataConfig { CatalogPath = snapshot, CatalogRevision = revision, DataKind = "book_depth", MarketKey = _spot.Id },
            ],
        };
        var whole = await NodeWithEmaProvider().RunAsync(run);
        var streamed = await NodeWithEmaProvider().RunAsync(run with { ChunkSize = chunk });
        Assert.Equal(candles.Count * (perBar + 1L), streamed.Iterations);
        Assert.Equal(whole.Iterations, streamed.Iterations);
        Assert.Equal(whole.TotalEvents, streamed.TotalEvents);
        Assert.Equal(whole.BacktestStart, streamed.BacktestStart);
        Assert.Equal(whole.BacktestEnd, streamed.BacktestEnd);
        Assert.NotEmpty(whole.Fills);
        Assert.Equal(whole.Fills.Select(f => (f.EventTime, f.Side, f.LastQty, f.LastPx, f.Commission)),
            streamed.Fills.Select(f => (f.EventTime, f.Side, f.LastQty, f.LastPx, f.Commission)));
        Assert.Equal(whole.EquityCurves[Currencies.USDT], streamed.EquityCurves[Currencies.USDT]);
    }

    [Fact]
    public void Terminal_close_is_opt_in_for_old_and_new_configuration_files()
    {
        const string original = """{"venues":[],"data":[]}""";
        var old = JsonSerializer.Deserialize<BacktestRunConfig>(original, BytexJson.Strict)!;
        Assert.False(old.ClosePositionsAtEnd);
        Assert.False(JsonSerializer.SerializeToElement(old, BytexJson.Options).TryGetProperty("closePositionsAtEnd", out _));
        const string requested = """{"venues":[],"data":[],"closePositionsAtEnd":true}""";
        var config = JsonSerializer.Deserialize<BacktestRunConfig>(requested, BytexJson.Strict)!;
        Assert.True(config.ClosePositionsAtEnd);
        Assert.True(JsonSerializer.SerializeToElement(config, BytexJson.Options).GetProperty("closePositionsAtEnd").GetBoolean());
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BacktestRunConfig>(
            """{"venues":[],"data":[],"closePositionsAtEnd":"true"}""", BytexJson.Strict));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Terminal_close_precedes_strategy_stop_and_replaces_the_last_candle_mark(int? chunk)
    {
        await WriteGoldenCatalogAsync();
        var run = GoldenRun("terminal") with { ChunkSize = chunk, ClosePositionsAtEnd = true };
        var result = await NodeWithEmaProvider().RunAsync(run);
        Assert.True(result.ClosePositionsAtEnd);
        Assert.Equal("shutdown", Assert.Single(result.Positions, p => p.TsClosed == result.BacktestEnd).ExitReason);
        Assert.Equal([99.25m, 101.75m, 104.25m, 99.75m, 102.25m, 101.00m], result.Fills.Select(f => f.LastPx.Value));
        Assert.Equal(0.404m, result.Fills[^1].Commission.Amount);
        var final = Assert.Single(result.EquityCurves[Currencies.USDT], point => point.Timestamp == result.BacktestEnd);
        Assert.Equal(9_991.067m, final.Equity);
        Assert.Contains("<td>shutdown</td>", TearsheetWriter.ToHtml(result), StringComparison.Ordinal);
        using JsonDocument report = JsonDocument.Parse(ReportWriter.ToJson(result));
        Assert.True(report.RootElement.GetProperty("closePositionsAtEnd").GetBoolean());
        Assert.Single(report.RootElement.GetProperty("positions").EnumerateArray(), p => p.GetProperty("exitReason").GetString() == "shutdown");
    }

    [Fact]
    public async Task Run_from_configuration_reproduces_the_hand_derived_golden_backtest()
    {
        await WriteGoldenCatalogAsync();

        BacktestResult result = await NodeWithEmaProvider().RunAsync(GoldenRun("node-golden"));

        Assert.Equal("node-golden", result.RunId);
        Assert.Equal(12, result.Iterations);
        Assert.Equal([99.25m, 101.75m, 104.25m, 99.75m, 102.25m, 101.00m], result.Fills.Select(f => f.LastPx.Value));
        CurrencyStatistics usdt = result.Currencies.Single(c => c.Currency.Equals(Currencies.USDT));
        Assert.Equal(10_000m, usdt.StartingBalance);
        Assert.Equal(9_991.067m, usdt.EndingBalance);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task Unrelated_catalog_cannot_override_the_traded_streams_fees(int? chunk)
    {
        await WriteGoldenCatalogAsync();
        CurrencyPair eth = TestInstruments.EthSpot(TestInstruments.Sim);
        CurrencyPair staleBtc = new(new InstrumentSpec
        {
            Id = _spot.Id,
            AssetClass = _spot.AssetClass,
            InstrumentClass = _spot.InstrumentClass,
            QuoteCurrency = _spot.QuoteCurrency,
            BaseCurrency = _spot.BaseCurrency,
            PricePrecision = _spot.PricePrecision,
            SizePrecision = _spot.SizePrecision,
            PriceIncrement = _spot.PriceIncrement,
            SizeIncrement = _spot.SizeIncrement,
            MakerFee = _spot.MakerFee,
            TakerFee = 0.001m,
        });
        string otherPath = Path.Combine(_root, "eth-quotes");
        MarketArchive other = new(otherPath);
        await other.WriteInstrumentsAsync([eth, staleBtc]);
        await other.WriteQuoteTicksAsync([Scripted.Quote(eth, 1_000, 50m, 50.10m)]);
        BacktestDataConfig quotes = new() { CatalogPath = otherPath, DataKind = "quotes", MarketKey = eth.Id };
        BacktestRunConfig run = GoldenRun("catalog-fees");

        BacktestResult result = await NodeWithEmaProvider().RunAsync(run with { Data = [quotes, .. run.Data], ChunkSize = chunk });

        Assert.Equal(99.25m, result.Fills[0].LastPx.Value);
        Assert.Equal(0.397m, result.Fills[0].Commission.Amount);
        Assert.Equal(9_991.067m, result.Currencies.Single(c => c.Currency.Equals(Currencies.USDT)).EndingBalance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Expected_revision_on_a_second_stream_rejects_an_unpinned_shared_catalog(bool chunked)
    {
        await WriteGoldenCatalogAsync();
        BacktestRunConfig run = GoldenRun("unpinned");
        BacktestDataConfig bars = Assert.Single(run.Data);
        run = run with { Data = [bars, bars with { CatalogRevision = new string('a', 64) }], ChunkSize = chunked ? 2 : null };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => NodeWithEmaProvider().RunAsync(run));

        Assert.Contains("unpinned catalog", error.Message);
        Assert.Contains(bars.CatalogPath, error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Conflicting_revisions_on_a_shared_catalog_refuse_the_second_stream(bool chunked)
    {
        await WriteGoldenCatalogAsync();
        string pinned = Path.Combine(_root, "snapshot");
        string revision = await ArchiveSnapshot.CreateAsync(CatalogPath, pinned, CancellationToken.None);
        string other = (revision[0] == '0' ? "1" : "0") + revision[1..];
        BacktestRunConfig run = GoldenRun("conflicting-revisions");
        BacktestDataConfig bars = Assert.Single(run.Data) with { CatalogPath = pinned, CatalogRevision = revision.ToUpperInvariant() };
        run = run with { Data = [bars, bars with { CatalogRevision = other }], ChunkSize = chunked ? 2 : null };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => NodeWithEmaProvider().RunAsync(run));

        Assert.Contains($"expected snapshot revision '{other}'", error.Message);
        Assert.Contains($"found '{revision}'", error.Message);
    }

    [Fact]
    public async Task Batch_run_returns_one_result_per_configuration_in_order()
    {
        await WriteGoldenCatalogAsync();

        IReadOnlyList<BacktestResult> results = await NodeWithEmaProvider().RunAsync([GoldenRun("size-2", 2m), GoldenRun("size-4", 4m)]);

        Assert.Equal(["size-2", "size-4"], results.Select(r => r.RunId));
        Assert.Equal(
            [9_991.067m, 9_982.134m], // the loss of 8.933 doubles with the trade size
            results.Select(r => r.Currencies.Single(c => c.Currency.Equals(Currencies.USDT)).EndingBalance));
    }

    [Fact]
    public async Task Run_end_time_limits_the_data_that_is_loaded_from_the_catalog()
    {
        // Stop after bar 7: one completed round trip (+4.196) and nothing else.
        await WriteGoldenCatalogAsync();

        BacktestResult result = await NodeWithEmaProvider().RunAsync(GoldenRun("first-seven", end: Scripted.Ms(7 * 60_000)));

        Assert.Equal(7, result.Iterations);
        Assert.Equal([99.25m, 101.75m], result.Fills.Select(f => f.LastPx.Value));
        Assert.Equal(10_004.196m, result.Currencies.Single(c => c.Currency.Equals(Currencies.USDT)).EndingBalance);
    }

    [Fact]
    public async Task Reports_are_written_into_a_directory_named_after_the_run()
    {
        await WriteGoldenCatalogAsync();
        string output = Path.Combine(_root, "reports");

        await NodeWithEmaProvider().RunAsync(GoldenRun("with-reports", outputDirectory: output));

        string runDirectory = Path.Combine(output, "with-reports");
        Assert.True(File.Exists(Path.Combine(runDirectory, "result.json")));
        Assert.True(File.Exists(Path.Combine(runDirectory, "fills.csv")));
        Assert.True(File.Exists(Path.Combine(runDirectory, "summary.txt")));
    }

    [Fact]
    public async Task Quote_data_from_the_catalog_drives_the_simulated_venue()
    {
        MarketArchive catalog = new(CatalogPath);
        await catalog.WriteInstrumentsAsync([_spot]);
        await catalog.WriteQuoteTicksAsync([Scripted.Quote(_spot, 1000, 100.00m, 100.10m), Scripted.Quote(_spot, 2000, 101.00m, 101.10m)]);
        BacktestRunConfig run = new()
        {
            Engine = new BacktestEngineConfig { RunId = "quotes" },
            Venues = [new BacktestVenueConfig { Venue = "SIM", StartingBalances = ["10000 USDT"] }],
            Data = [new BacktestDataConfig { CatalogPath = CatalogPath, DataKind = "quotes", MarketKey = _spot.Id }],
        };

        using BacktestEngine engine = await new BacktestNode().BuildEngineAsync(run);

        Assert.Equal(2, engine.Data.Count);
        Assert.Same(engine.Cache.Instrument(_spot.Id), engine.Exchanges[TestInstruments.Sim].Instruments[_spot.Id]);
        Assert.Equal(_spot.TakerFee, engine.Cache.Instrument(_spot.Id)!.TakerFee);
        Assert.Equal(_spot.PriceIncrement, engine.Cache.Instrument(_spot.Id)!.PriceIncrement);
    }

    [Fact]
    public async Task Instrument_missing_from_every_catalog_is_reported_before_anything_runs()
    {
        MarketArchive catalog = new(CatalogPath);
        await catalog.WriteBarsAsync(GoldenEmaCrossBacktestTests.Bars(_spot));

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => NodeWithEmaProvider().RunAsync(GoldenRun("no-instrument")));

        Assert.Contains("bx-market:v2/SIM/BTCUSDT", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_data_kind_is_rejected()
    {
        await WriteGoldenCatalogAsync();
        BacktestRunConfig run = GoldenRun("bad-kind") with
        {
            Data = [new BacktestDataConfig { CatalogPath = CatalogPath, DataKind = "candles", MarketKey = _spot.Id }],
        };

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => NodeWithEmaProvider().RunAsync(run));

        Assert.Contains("candles", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Strategy_from_an_unregistered_provider_is_rejected()
    {
        await WriteGoldenCatalogAsync();

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => new BacktestNode().RunAsync(GoldenRun("no-provider")));

        Assert.Contains(EmaCrossProvider.ProviderId, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Venue_configuration_maps_every_setting_onto_the_simulated_venue()
    {
        BacktestVenueConfig config = new()
        {
            Venue = "SIM",
            OmsType = OmsType.Hedging,
            AccountType = AccountType.Margin,
            BaseCurrency = "USDT",
            StartingBalances = ["2500.5 USDT", "0.75 BTC"],
            DefaultLeverage = 5m,
            BarExecution = BarExecutionMode.CloseOnly,
            ProbFillOnLimit = 0.25m,
            ProbSlippage = 0.75m,
            FillModelSeed = 7,
            Latency = TimeSpan.FromMilliseconds(30),
            RejectStopOrdersAtMarket = false,
        };

        SimulatedVenueConfig venue = config.ToVenueConfig();

        Assert.Equal(TestInstruments.Sim, venue.Venue);
        Assert.Equal(OmsType.Hedging, venue.OmsType);
        Assert.Equal(AccountType.Margin, venue.AccountType);
        Assert.Equal(Currencies.USDT, venue.BaseCurrency);
        Assert.Equal([new Money(2500.5m, Currencies.USDT), new Money(0.75m, Currencies.BTC)], venue.StartingBalances);
        Assert.Equal(5m, venue.DefaultLeverage);
        Assert.Equal(BarExecutionMode.CloseOnly, venue.BarExecution);
        Assert.Equal(0.25m, venue.FillModel!.ProbFillOnLimit);
        Assert.Equal(0.75m, venue.FillModel.ProbSlippage);
        Assert.Equal(1m, venue.FillModel.ProbFillOnStop);
        Assert.Equal(TimeSpan.FromMilliseconds(30), venue.LatencyModel!.InsertLatency);
        Assert.Equal(TimeSpan.FromMilliseconds(30), venue.LatencyModel.CancelLatency);
        Assert.False(venue.RejectStopOrdersAtMarket);
    }
}
