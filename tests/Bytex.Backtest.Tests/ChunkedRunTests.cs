using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Backtest.Tests;

// Why (R8.18): a run read each data config's whole range into a list and handed all of it over, so a dataset had to
// fit in memory about twice. Bars do not care - a year of one-minute data for an instrument is some 34 MB - but
// quote and book data do, at around 190 MB compressed per instrument-day, and a host that offers a month of it is
// offering something no run could consume.
//
// "Streaming" already existed and bounded nothing: the tradingRuntime stayed up between calls and the engine kept every
// element it had been given, so feeding a month in pieces still ended with the month in memory. A chunk size that
// looks applied and is not is worse than none, because the failure is an out-of-memory crash at some size nobody
// predicted rather than a limit somebody chose.
//
// So two things are asserted here and neither is "it runs": that a chunked run gives the SAME result as reading
// everything, and that it holds a chunk while doing it.
public sealed class ChunkedRunTests : IDisposable
{
    private readonly TempCatalog _catalog = new();

    private static readonly MarketKey _instrument = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT");

    public void Dispose() => _catalog.Dispose();

    private static QuoteTick Quote(long nanos, decimal price) =>
        new(_instrument, new Price(price, 2), new Price(price + 1m, 2), new Quantity(1m, 3), new Quantity(1m, 3), new UnixNanos(nanos), new UnixNanos(nanos));

    private static TradeTick Trade(long nanos, decimal price) =>
        new(_instrument, new Price(price, 2), new Quantity(1m, 3), AggressorSide.Buyer, new TradeId(nanos.ToString(System.Globalization.CultureInfo.InvariantCulture)), new UnixNanos(nanos), new UnixNanos(nanos));

    private sealed class TempCatalog : IDisposable
    {
        public TempCatalog()
        {
            Root = Path.Combine(Path.GetTempPath(), "bytex-chunk-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Catalog = new MarketArchive(Root);
        }

        public string Root { get; }

        public MarketArchive Catalog { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void A_chunked_run_lets_go_of_what_it_has_dispatched()
    {
        // The bound itself, at the engine. Without releasing, "streaming" merely accumulated: the same elements
        // stayed in _data for the life of the run and a chunk size decided nothing.
        using SimHarness sim = SimHarness.Spot();
        BacktestEngine engine = sim.Engine;

        engine.AddData(Enumerable.Range(1, 100).Select(i => (IData)Quote(i * 1_000_000_000L, 100m + i)));
        engine.Run(streaming: true);

        Assert.Equal(100, engine.Data.Count);

        int released = engine.ReleaseDispatched();

        Assert.Equal(100, released);
        Assert.Empty(engine.Data);
    }

    [Fact]
    public void Data_that_goes_backwards_is_refused_rather_than_silently_skipped()
    {
        // A chunk out of order is not a smaller problem than out-of-order data inside one: the run's cursor has
        // already passed that moment, so those elements would be dispatched late or not at all, and a strategy would
        // simply behave oddly.
        using SimHarness sim = SimHarness.Spot();
        BacktestEngine engine = sim.Engine;

        engine.AddData([Quote(5_000_000_000L, 100m)]);
        engine.Run(streaming: true);
        engine.ReleaseDispatched();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => engine.AddData([Quote(1_000_000_000L, 100m)]));

        Assert.Contains("already dispatched", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_chunked_run_and_a_whole_one_produce_the_same_result()
    {
        // The property that makes the feature usable: choosing a chunk size is a memory decision, never a different
        // answer. If these ever diverge, somebody's backtest depends on how much memory their machine had.
        await _catalog.Catalog.WriteInstrumentsAsync([TestInstruments.Spot()]);
        await _catalog.Catalog.WriteQuoteTicksAsync(Enumerable.Range(1, 60).Select(i => Quote(i * 1_000_000_000L, 100m + (i % 7))));
        await _catalog.Catalog.WriteTradeTicksAsync(Enumerable.Range(1, 60).Select(i => Trade((i * 1_000_000_000L) + 500_000_000L, 100m + (i % 5))));

        BacktestRunConfig whole = Run(chunk: null);
        BacktestRunConfig chunked = Run(chunk: 7);

        BacktestNode node = new(new Core.Plugins.PluginRegistry());
        BacktestResult full = await node.RunAsync(whole);
        BacktestResult pieces = await node.RunAsync(chunked);

        Assert.Equal(full.TotalEvents, pieces.TotalEvents);
        Assert.Equal(full.Iterations, pieces.Iterations);
        Assert.Equal(full.BacktestStart, pieces.BacktestStart);
        Assert.Equal(full.BacktestEnd, pieces.BacktestEnd);
    }

    [Fact]
    public async Task Chunked_startup_history_includes_the_latest_quotes_before_the_run_start()
    {
        await _catalog.Catalog.WriteInstrumentsAsync([TestInstruments.Spot()]);
        await _catalog.Catalog.WriteQuoteTicksAsync(Enumerable.Range(1, 5).Select(i => Quote(i * 1_000_000_000L, 100m + i)));

        StartupProvider provider = new();
        BacktestNode node = provider.Node();
        BacktestRunConfig run = Run(chunk: null);
        run = run with
        {
            Start = UnixNanos.FromSeconds(4),
            Data = [run.Data[0] with { Start = UnixNanos.FromSeconds(1) }],
            RuntimeModules = [provider.Definition],
        };

        BacktestResult whole = await node.RunAsync(run);
        Assert.Equal([102m, 103m], provider.Bids);
        provider.Bids.Clear();

        BacktestResult pieces = await node.RunAsync(run with { ChunkSize = 1 });
        Assert.Equal([102m, 103m], provider.Bids);
        Assert.Equal(2, whole.Iterations);
        Assert.Equal(whole.Iterations, pieces.Iterations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_large_pre_start_range_never_fills_the_dispatch_batch(bool requestHistory)
    {
        const int earlier = 8192;
        await _catalog.Catalog.WriteInstrumentsAsync([TestInstruments.Spot()]);
        await _catalog.Catalog.WriteQuoteTicksAsync(Enumerable.Range(1, earlier + 3)
            .Select(i => Quote(i * UnixNanos.NanosPerSecond, 100m + i)));
        using BatchLog log = new();
        StartupProvider provider = new();
        BacktestNode node = provider.Node(log);
        BacktestRunConfig run = Run(chunk: 1);
        run = run with
        {
            Start = UnixNanos.FromSeconds(earlier + 1),
            Data = [run.Data[0] with { Start = UnixNanos.Zero }],
            RuntimeModules = requestHistory ? [provider.Definition] : [],
        };

        BacktestResult result = await node.RunAsync(run);

        Assert.Equal(3, result.Iterations);
        Assert.Equal([1, 1, 1], log.Totals);
        Assert.Equal(requestHistory ? [100m + earlier - 1, 100m + earlier] : Array.Empty<decimal>(), provider.Bids);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_missing_pre_start_segment_fails_only_a_run_that_requests_it(bool requestHistory)
    {
        await _catalog.Catalog.WriteInstrumentsAsync([TestInstruments.Spot()]);
        await _catalog.Catalog.WriteQuoteTicksAsync([Quote(1, 101m), Quote(2, 102m)]);
        ArchiveSegment prefix = Assert.Single(_catalog.Catalog.Segments("quotes", _instrument.Value));
        _catalog.Catalog.Store.Delete(prefix.ObjectKey);
        await _catalog.Catalog.WriteQuoteTicksAsync([Quote(3, 103m)]);
        StartupProvider provider = new();
        BacktestRunConfig run = Run(chunk: 1);
        run = run with
        {
            Start = new UnixNanos(3),
            Data = [run.Data[0] with { Start = UnixNanos.Zero }],
            RuntimeModules = requestHistory ? [provider.Definition] : [],
        };

        if (requestHistory)
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => provider.Node().RunAsync(run));
        }
        else
        {
            BacktestResult result = await provider.Node().RunAsync(run);
            Assert.Equal(1, result.Iterations);
        }
    }

    [Fact]
    public async Task Each_startup_request_gets_its_own_history_and_active_ties_stay_together()
    {
        await _catalog.Catalog.WriteInstrumentsAsync([TestInstruments.Spot()]);
        await _catalog.Catalog.WriteQuoteTicksAsync(Enumerable.Range(1, 8).Select(i => Quote(i * UnixNanos.NanosPerSecond, 100m + i)));
        await _catalog.Catalog.WriteTradeTicksAsync(Enumerable.Range(1, 8).Select(i => Trade(i * UnixNanos.NanosPerSecond, 200m + i)));
        using BatchLog log = new();
        StartupProvider provider = new() { RequestTrades = true };
        BacktestNode node = provider.Node(log);
        BacktestRunConfig run = Run(chunk: null);
        run = run with
        {
            Start = UnixNanos.FromSeconds(5),
            End = UnixNanos.FromSeconds(6),
            Data =
            [
                run.Data[0] with { Start = UnixNanos.FromSeconds(1), End = UnixNanos.FromSeconds(8) },
                run.Data[1] with { Start = UnixNanos.FromSeconds(2) },
            ],
            RuntimeModules = [provider.Definition],
        };
        BacktestResult whole = await node.RunAsync(run);
        Assert.Equal([103m, 104m], provider.Bids);
        Assert.Equal([203m, 204m], provider.Trades);
        provider.Bids.Clear();
        provider.Trades.Clear();
        log.Totals.Clear();

        BacktestResult pieces = await node.RunAsync(run with { ChunkSize = 1 });

        Assert.Equal([103m, 104m], provider.Bids);
        Assert.Equal([203m, 204m], provider.Trades);
        Assert.Equal([2, 2], log.Totals);
        Assert.Equal(4, pieces.Iterations);
        Assert.Equal(whole.EquityCurves[Currencies.USDT], pieces.EquityCurves[Currencies.USDT]);
    }

    [Theory]
    [InlineData(null, 4)]
    [InlineData(3, 6)]
    public async Task A_request_is_limited_from_the_correct_edge_after_merging_matching_streams(int? from, int through)
    {
        await _catalog.Catalog.WriteInstrumentsAsync([TestInstruments.Spot()]);
        await _catalog.Catalog.WriteQuoteTicksAsync(Enumerable.Range(1, 7).Select(i => Quote(i * UnixNanos.NanosPerSecond, 100m + i)));
        StartupProvider provider = new()
        {
            From = from is { } second ? UnixNanos.FromSeconds(second) : null,
            Through = UnixNanos.FromSeconds(through),
        };
        BacktestNode node = provider.Node();
        BacktestRunConfig run = Run(chunk: 1);
        BacktestDataConfig quotes = run.Data[0];
        run = run with
        {
            Start = UnixNanos.FromSeconds(7),
            Data =
            [
                quotes with { Start = UnixNanos.FromSeconds(4) },
                quotes with { Start = UnixNanos.FromSeconds(2), End = UnixNanos.FromSeconds(3) },
            ],
            RuntimeModules = [provider.Definition],
        };

        BacktestResult result = await node.RunAsync(run);

        Assert.Equal([103m, 104m], provider.Bids);
        Assert.Equal(1, result.Iterations);
    }

    [Fact]
    public async Task History_only_input_runs_startup_once_without_dispatching_or_repeating_its_last_quote()
    {
        await _catalog.Catalog.WriteInstrumentsAsync([TestInstruments.Spot()]);
        await _catalog.Catalog.WriteQuoteTicksAsync(Enumerable.Range(1, 5).Select(i => Quote(i * UnixNanos.NanosPerSecond, 100m + i)));
        using BatchLog log = new();
        StartupProvider provider = new() { Limit = null };
        BacktestNode node = provider.Node(log);
        BacktestRunConfig run = Run(chunk: 1);
        run = run with
        {
            Start = UnixNanos.FromSeconds(6),
            Data = [run.Data[0] with { Start = UnixNanos.FromSeconds(2) }],
            RuntimeModules = [provider.Definition],
        };

        BacktestResult result = await node.RunAsync(run);

        Assert.Equal(0, result.Iterations);
        Assert.Equal(UnixNanos.FromSeconds(5), result.BacktestEnd);
        Assert.Equal([102m, 103m, 104m, 105m], provider.Bids);
        Assert.Equal([1], log.Totals);
    }

    // Measure how many rows AddData actually holds, including unreleased rows from any earlier batch.
    private sealed class BatchLog : ILoggerFactory, ILogger
    {
        public List<int> Totals { get; } = [];
        public ILogger CreateLogger(string categoryName) => categoryName == typeof(BacktestEngine).FullName ? this : NullLogger.Instance;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> fields && fields.FirstOrDefault(p => p.Key == "Total").Value is int total)
            {
                Totals.Add(total);
            }
        }
    }

    private sealed class StartupProvider : IRuntimeModuleProvider
    {
        public string Id => "startup";
        public RuntimeModuleDefinition Definition => new(Id, "startup", System.Text.Json.JsonSerializer.SerializeToElement(new { }));
        public bool RequestTrades { get; init; }
        public UnixNanos? From { get; init; }
        public UnixNanos? Through { get; init; }
        public int? Limit { get; init; } = 2;
        public List<decimal> Bids { get; } = [];
        public List<decimal> Trades { get; } = [];
        public IReadOnlyList<StrategyDescriptor> Describe() => [];
        public ValidationResult Validate(RuntimeModuleDefinition definition) => ValidationResult.Valid;
        public RuntimeModule Create(RuntimeModuleDefinition definition) => new StartupProbe(this);

        public BacktestNode Node(ILoggerFactory? log = null)
        {
            BacktestNode node = new(loggerFactory: log);
            node.Registry.AddRuntimeModuleProvider(this);
            return node;
        }
    }

    private sealed class StartupProbe(StartupProvider provider) : RuntimeModule(
        new RuntimeModuleConfig { RuntimeModuleId = new RuntimeModuleId("Startup-001") })
    {
        protected override void OnStart()
        {
            RequestQuoteTicks(_instrument, provider.From, provider.Through, provider.Limit);
            if (provider.RequestTrades)
            {
                RequestTradeTicks(_instrument, limit: 2);
            }
        }

        protected override void OnHistoricalData(IData data)
        {
            if (data is QuoteTick quote)
            {
                provider.Bids.Add(quote.Bid.Value);
            }
            else if (data is TradeTick trade)
            {
                provider.Trades.Add(trade.Price.Value);
            }
        }
    }

    [Fact]
    public void Releasing_a_prefix_keeps_newly_appended_ties_and_the_undispatched_tail()
    {
        using SimHarness sim = SimHarness.Spot();
        BacktestEngine engine = sim.Engine;
        engine.AddData([Quote(10, 90), Quote(20, 92)]);
        engine.Run(end: new UnixNanos(10), streaming: true);
        engine.AddData([Quote(10, 91)]);
        Assert.Equal(1, engine.ReleaseDispatched());
        Assert.Equal(2, engine.Data.Count);
        engine.Run();
        Assert.Equal(3, engine.Iteration);
        Assert.Equal(2, engine.GetResult().EquityCurves[Currencies.USDT].Count);
        Assert.Equal(3, sim.Strategy.Journal.Count);
        Assert.Contains("91.00", sim.Strategy.Journal[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_released_chunk_can_be_followed_by_another_event_at_the_same_instant()
    {
        using SimHarness sim = SimHarness.Spot();
        sim.Engine.AddData([Quote(10, 90)]);
        sim.Engine.Run(streaming: true);
        sim.Engine.ReleaseDispatched();
        sim.Engine.AddData([Quote(10, 91)]);
        sim.Engine.Run();
        Assert.Equal(2, sim.Engine.Iteration);
        Assert.Single(sim.Engine.GetResult().EquityCurves[Currencies.USDT]);
    }

    [Fact]
    public void Rejecting_an_out_of_order_chunk_discards_the_entire_chunk()
    {
        using SimHarness sim = SimHarness.Spot();
        sim.Engine.AddData([Quote(10, 90)]);
        sim.Engine.Run(streaming: true);
        Assert.Throws<InvalidOperationException>(() => sim.Engine.AddData([Quote(15, 91), Quote(9, 93)]));
        Assert.Single(sim.Engine.Data);
        sim.Engine.AddData([Quote(20, 92)]);
        sim.Engine.Run();
        Assert.Equal(2, sim.Engine.Iteration);
    }

    private BacktestRunConfig Run(int? chunk) => new()
    {
        Engine = new BacktestEngineConfig { RunId = chunk is null ? "whole" : "chunked" },
        ChunkSize = chunk,
        Venues = [new BacktestVenueConfig { Venue = "SIM", StartingBalances = ["100000 USDT"] }],
        Data =
        [
            new BacktestDataConfig { CatalogPath = _catalog.Root, DataKind = "quotes", MarketKey = _instrument },
            new BacktestDataConfig { CatalogPath = _catalog.Root, DataKind = "trades", MarketKey = _instrument },
        ],
    };
}
