using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Data;

namespace Bytex.Backtest;

/// <summary>Logical inputs and behavior are distinct from each physical archive receipt.</summary>
public sealed record HistoricalRunResult(BacktestResult Result, string DataSha256, string ConfigurationSha256,
    long Count, long WarmupCount);

public sealed partial class BacktestNode
{
    /// <summary>
    /// Execute an explicitly pinned historical run. For fixed UTC candles, Start is an inclusive open
    /// and End is the exclusive open boundary (inclusive final close). Instantaneous streams use
    /// inclusive event bounds. A bar stream starting earlier than the run supplies warm-up candidates.
    /// No in-progress bar, pre-window order or future history response is exposed.
    /// </summary>
    public Task<HistoricalRunResult> RunHistoricalAsync(BacktestRunConfig run, CancellationToken ct = default) =>
        RunHistoricalCoreAsync(run, null, ct);

    private async Task<HistoricalRunResult> RunHistoricalCoreAsync(BacktestRunConfig run,
        VaultArchiveStore? session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        ct.ThrowIfCancellationRequested();
        run = HistoricalSettings(run, session);
        var primary = PrimaryDispatch is null ? null : run.Data.Select(d => d.CandleSeries).FirstOrDefault(s => s != null);
        var catalogs = session == null ? OpenCatalogs(run.Data) :
            new Dictionary<string, MarketArchive>(StringComparer.Ordinal) { [session.Location] = new(session) };
        Dictionary<MarketKey, Instrument> instruments = [];
        foreach (var stream in run.Data)
        {
            MarketKey key = MarketOf(stream);
            if (instruments.ContainsKey(key)) { continue; }
            Instrument instrument = catalogs[stream.CatalogPath].Instrument(key)
                ?? throw new InvalidDataException("A selected market is missing from its archive.");
            if (instrument.Id != key || catalogs.Any(c => c.Key != stream.CatalogPath && c.Value.Instrument(key) != null))
            {
                throw new InvalidDataException("Each historical market must resolve to one instrument.");
            }
            instruments.Add(key, instrument);
        }
        string configuration = HistoricalConfiguration.Hash(run, instruments);
        using var inputs = new HistoricalInputs(instruments);
        List<IData> active = [];
        List<IData> earlier = [];
        foreach (var stream in run.Data)
        {
            var archive = catalogs[stream.CatalogPath];
            UnixNanos? from = stream.Start ?? run.Start;
            UnixNanos? through = stream.End;
            if (run.End is { } limit && (through == null || through > limit)) { through = limit; }
            IReadOnlyList<IData> data = await archive.ReadByEventTimeAsync(stream.DataKind, MarketOf(stream),
                stream.CandleSeries, from, through, ct).ConfigureAwait(false);
            if (session != null && data.Count == 0)
            {
                throw new InvalidDataException("Missing requested historical Vault stream.");
            }
            if (stream.CandleSeries is { } series) { CheckCoverage(series, from, through, data); }
            foreach (IData raw in data)
            {
                ct.ThrowIfCancellationRequested();
                if (raw is Bar bar)
                {
                    long open = HistoricalInputs.OpenTime(bar);
                    if (from is { } lower && open < lower.Value) { continue; }
                    if (run.Start is { } start && open < start.Value)
                    {
                        if (bar.EventTime <= start) { earlier.Add(inputs.Normalize(bar)); }
                        continue;
                    }
                }
                else if (run.Start is { } boundary && raw.EventTime < boundary) { continue; }
                active.Add(inputs.Normalize(raw));
            }
        }

        if (active.Count == 0) { throw new InvalidDataException("No historical events in the trading window."); }
        // Suppress the normal availability-time loader. The sealed catalogs, plugin registry,
        // venues, order policies, fees and seeded fill models all follow the ordinary build path.
        using var engine = await BuildEngineAsync(run with { ChunkSize = 1 }, catalogs, ct).ConfigureAwait(false);

        // Lab inserts bars in document order before the same-time ticks and book. In particular
        // the executable ask of a simultaneous quote cannot price an order at that close.
        var documents = engine.TradingRuntime.ModuleHost.Strategies.OfType<IHistoricalStreamOrder>().ToArray();
        if (session != null)
        {
            // A minute subscription cannot satisfy a daily document. A subscription represented
            // only in the warm-up cannot produce decisions in the trading window either.
            var available = active.OfType<Bar>().Select(b => b.CandleSeries).ToHashSet();
            foreach (var required in documents.SelectMany(d => d.Series).Distinct())
            {
                if (!required.IsProvider || !available.Contains(required))
                {
                    throw new InvalidDataException("A native document candle series is missing in the Vault trading window.");
                }
            }
        }
        inputs.SetDocumentOrder(documents.SelectMany(d => d.Markets).Distinct(),
            documents.SelectMany(d => d.Series).Distinct());
        var events = inputs.Order(active);
        var candidates = inputs.OrderWarmup(earlier).Cast<Bar>().ToArray();

        // Documents process secondary series before the primary at a tie. Deduplicate shared
        // warm-up records across strategies and order that subset canonically before dispatch.
        HashSet<Bar> warmed = [];
        bool started = false;
        long warmupCount = 0;
        foreach (var strategy in engine.TradingRuntime.ModuleHost.Strategies.OfType<IHistoricalWarmup>())
        {
            strategy.Prepare(candidates, row =>
            {
                if (started) { throw new InvalidOperationException("Warm-up continued after the first dispatch."); }
                warmed.Add(row);
            });
        }
        engine.HistoricalDispatch = item =>
        {
            ct.ThrowIfCancellationRequested();
            if (!started)
            {
                started = true;
                foreach (var row in candidates)
                {
                    if (warmed.Remove(row)) { inputs.ObserveWarmup(row); }
                }
                if (warmed.Count != 0) { throw new InvalidDataException("Unverified warm-up input."); }
                warmupCount = inputs.Count;
            }
            inputs.Observe(item);
            if (item is Bar bar && PrimaryDispatch is { } dispatch &&
                bar.CandleSeries == (PrimarySeries is null ? primary : PrimarySeries()))
            {
                dispatch(bar);
            }
        };
        engine.AddData(events);
        // Keep history available across execution chunks. A chunk may never split a group of
        // simultaneous events. As with ordinary runs only the last chunk ends the strategy.
        if (run.ChunkSize is { } size)
        {
            int at = 0;
            while (events.Count - at > size)
            {
                ct.ThrowIfCancellationRequested();
                at += size;
                UnixNanos time = events[at - 1].EventTime;
                while (at < events.Count && events[at].EventTime == time) { at++; }
                if (at == events.Count) { break; }
                engine.Run(run.Start, time, streaming: true);
                if (engine.TradingRuntime.ModuleHost.Strategies.Any(s => s.IsFaulted))
                {
                    throw new InvalidOperationException("Historical strategy faulted.");
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        engine.Run(run.Start, run.End, streaming: run.ClosePositionsAtEnd);
        if (run.ClosePositionsAtEnd) { engine.EndWithPaperClose(); }
        BeforeReport?.Invoke(engine);
        var result = engine.GetResult();
        if (result.AllFaults.Count != 0 || result.Iterations != events.Count ||
            inputs.Count != events.Count + warmupCount)
        {
            throw new InvalidOperationException("Incomplete historical execution cannot produce a receipt.");
        }
        return new HistoricalRunResult(result, inputs.Finish(), configuration, inputs.Count, warmupCount);
    }

    /// <summary>
    /// Run the native batch planner in stable plan order. Each point has independent engines, seeds,
    /// decisions and receipts. Failure of any point prevents a partial batch from qualifying.
    /// </summary>
    public async Task<IReadOnlyList<HistoricalRunResult>> RunHistoricalBatchAsync(BacktestBatchConfig batch,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        List<HistoricalRunResult> results = [];
        foreach (var point in BacktestBatchPlanner.Expand(batch))
        {
            results.Add(await RunHistoricalAsync(point.Run, ct).ConfigureAwait(false));
        }
        return results;
    }

    // A provider candle represents one complete native slot. Empty tails shorter than an interval
    // are not requested slots. An unrelated instrument or tick cannot cover a missing candle.
    private static void CheckCoverage(CandleSeries series, UnixNanos? from, UnixNanos? through, IReadOnlyList<IData> rows)
    {
        if (from > through) { throw new InvalidDataException($"Empty historical interval for {series}."); }
        long step = HistoricalInputs.Interval(series);
        long offset = HistoricalInputs.GridOffset(series);
        long? expected = from is { } first ? (long)(((Int128)first.Value + offset + step - 1) / step) : null;
        long? limit = through is { } last ? (long)(((Int128)last.Value + offset) / step) : null;
        int eligible = 0;
        foreach (IData item in rows)
        {
            if (item is not Bar row || row.CandleSeries != series)
            { throw new InvalidDataException($"Historical stream identity disagrees with the requested candle series {series}."); }
            long open = HistoricalInputs.OpenTime(row);
            if (from is { } lower && open < lower.Value) { continue; }
            eligible++;
            long index = (long)(((Int128)open + offset) / step);
            if (expected is { } required && index != required)
            {
                throw new InvalidDataException($"Missing or duplicate historical slot for {series} at {(Int128)required * step - offset}.");
            }
            expected = index + 1;
        }
        if (expected is null || (limit is { } end && expected < end) || (limit is null && eligible == 0))
        {
            throw new InvalidDataException($"Incomplete historical candle coverage for {series}.");
        }
    }

    private static MarketKey MarketOf(BacktestDataConfig stream) =>
        stream.MarketKey ?? stream.CandleSeries?.MarketKey ?? throw new InvalidDataException("Missing historical market.");

    private static BacktestRunConfig HistoricalSettings(BacktestRunConfig run, VaultArchiveStore? session)
    {
        var runtime = run.Engine.TradingRuntime;
        if (runtime.Environment != TradingEnvironment.Backtest || runtime.LoadState || runtime.SaveState ||
            run.Engine.Statistics.Count != 0 || run.OutputDirectory != null)
        {
            throw new InvalidOperationException("Historical execution requires a self-contained in-memory backtest.");
        }
        if (run.ChunkSize <= 0 || run.Start?.Value < 0 || run.End?.Value < 0 || run.Start > run.End)
        {
            throw new ArgumentException("Invalid historical range or chunk size.");
        }
        if (run.Data.Count == 0 || run.Data.Any(d => string.IsNullOrWhiteSpace(d.CatalogRevision) ||
            d.Start?.Value < 0 || d.End?.Value < 0 || d.Start > d.End ||
            (session == null ? d.CatalogPath.Contains("://", StringComparison.Ordinal) :
                d.CatalogPath != session.Location || d.CatalogRevision != session.ExpectedRevision)))
        {
            throw new InvalidOperationException(session == null
                ? "Select bounded local streams with expected snapshot revisions."
                : "Every stream must select the authorized Vault location and its expected revision.");
        }
        UnixNanos? sharedStart = run.Data.Select(d => d.Start).Append(run.Start).Max();
        UnixNanos? sharedEnd = run.Data.Select(d => d.End).Append(run.End).Min();
        if (sharedStart > sharedEnd) { throw new InvalidDataException("Historical stream intervals have no common instant."); }
        foreach (var stream in run.Data)
        {
            bool bars = string.Equals(stream.DataKind, "bars", StringComparison.OrdinalIgnoreCase);
            if (bars != (stream.CandleSeries is not null) || (stream.CandleSeries is { } series &&
                stream.MarketKey is { } key && series.MarketKey != key))
            { throw new InvalidDataException($"Historical stream identity is inconsistent for {stream.DataKind} and {stream.CandleSeries}."); }
        }
        return run with
        {
            Venues = run.Venues.OrderBy(v => v.Venue, StringComparer.Ordinal).ToArray(),
            Data = run.Data.Select(d => d with { DataKind = d.DataKind.ToLowerInvariant() })
                .OrderBy(d => MarketOf(d).Value, StringComparer.Ordinal)
                .ThenBy(d => d.DataKind, StringComparer.Ordinal)
                .ThenBy(d => d.CandleSeries?.ToString(), StringComparer.Ordinal)
                .ThenBy(d => d.Start?.Value).ThenBy(d => d.End?.Value).ToArray(),
        };
    }
}
