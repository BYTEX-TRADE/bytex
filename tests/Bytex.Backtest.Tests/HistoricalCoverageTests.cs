using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

public sealed class HistoricalCoverageTests : IDisposable
{
    private static readonly CryptoPerpetual Instrument = TestInstruments.Perp();
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bytex-coverage-");

    public void Dispose() => _root.Delete(recursive: true);

    // Minute zero is a UTC boundary for all three native intervals used here.
    private static UnixNanos At(int minute) => new(1_797_206_400_000_000_000 + minute * UnixNanos.NanosPerMinute);
    private static CandleSeries Series(int step) => new(Instrument.Id, new SamplingRule(step, SamplingMethod.Minute, PriceType.Last));

    private static Bar Candle(int open, int step = 1, decimal volume = 5)
    {
        UnixNanos close = At(open + step);
        return new Bar(Series(step), Instrument.MakePrice(100), Instrument.MakePrice(104), Instrument.MakePrice(98),
            Instrument.MakePrice(101), Instrument.MakeQuantity(volume), close, close);
    }

    private async Task<BacktestRunConfig> SnapshotAsync(Bar[] bars, params int[] quoteMinutes)
    {
        string source = Path.Combine(_root.FullName, "source");
        string snapshot = Path.Combine(_root.FullName, "snapshot");
        var archive = new MarketArchive(source);
        await archive.WriteInstrumentsAsync([Instrument]);
        if (bars.Length > 0) { await archive.WriteBarsAsync(bars); }
        if (quoteMinutes.Length > 0)
        {
            await archive.WriteQuoteTicksAsync(quoteMinutes.Select(m => new QuoteTick(Instrument.Id,
                Instrument.MakePrice(99), Instrument.MakePrice(101), Instrument.MakeQuantity(3),
                Instrument.MakeQuantity(2), At(m), At(m))));
        }
        string revision = await ArchiveSnapshot.CreateAsync(source, snapshot);
        return new BacktestRunConfig
        {
            Start = At(0),
            End = At(3),
            Venues = [new BacktestVenueConfig { Venue = "SIM", AccountType = AccountType.Margin, StartingBalances = ["10000 USDT"] }],
            Data = [new BacktestDataConfig { CatalogPath = snapshot, CatalogRevision = revision, DataKind = "bars", CandleSeries = Series(1) }],
        };
    }

    private static BacktestDataConfig Quotes(BacktestDataConfig stream) =>
        stream with { DataKind = "quotes", MarketKey = Instrument.Id, CandleSeries = null };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Issue3114_PrimaryClosesAreIndependentOfTheQuoteStreamOrder(bool quotesFirst)
    {
        var candles = new[] { Candle(0), Candle(1), Candle(2) };
        var run = await SnapshotAsync(candles, 1, 2, 3);
        var bars = run.Data[0];
        List<Bar> sample = [];
        var node = new BacktestNode { PrimaryDispatch = sample.Add };
        var result = await node.RunHistoricalAsync(run with { Data = quotesFirst ? [Quotes(bars), bars] : [bars, Quotes(bars)] });
        Assert.Equal(6L, result.Count);
        Assert.Equal(candles.Select(c => (c.EventTime, c.Close)), sample.Select(c => (c.EventTime, c.Close)));
    }

    [Fact]
    public async Task Issue3114_PrimarySeriesComesFromTheStrategyWithMultipleBarStreams()
    {
        var primary = Candle(0, 3) with { Close = Instrument.MakePrice(102m) };
        var run = await SnapshotAsync([Candle(0), Candle(1), Candle(2), primary]);
        var secondary = run.Data[0];
        var selected = secondary with { CandleSeries = primary.CandleSeries };
        List<Bar> samples = [];
        var node = new BacktestNode { PrimaryDispatch = samples.Add, PrimarySeries = () => primary.CandleSeries };
        var first = await node.RunHistoricalAsync(run with { Data = [secondary, selected] });
        var second = await node.RunHistoricalAsync(run with { Data = [selected, secondary] });
        Assert.Equal(4L, first.Count);
        Assert.Equal(first.Count, second.Count);
        Assert.Equal(first.DataSha256, second.DataSha256);
        Assert.Equal(new[] { primary, primary }, samples);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Issue2999_MondayAlignedPinnedWeeksRejectOnlyMissingCoverage(bool missing)
    {
        var start = UnixNanos.Parse("2024-01-01T00:00:00Z");
        var series = new CandleSeries(Instrument.Id, new SamplingRule(1, SamplingMethod.Week, PriceType.Last));
        Bar Week(int number)
        {
            var close = start + TimeSpan.FromDays(7 * number);
            return Candle(0) with { CandleSeries = series, EventTime = close, CreatedTime = close };
        }
        var run = await SnapshotAsync(missing ? [Week(2)] : [Week(1), Week(2)]);
        run = run with { Data = [run.Data[0] with { CandleSeries = series }], Start = start, End = Week(2).EventTime };
        var node = new BacktestNode();
        if (missing)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => node.RunHistoricalAsync(run));
            return;
        }
        Assert.Equal(2L, (await node.RunHistoricalAsync(run)).Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Missing_first_interior_or_final_slot_is_refused_even_with_adjacent_bars(int missing)
    {
        // A close at Start and a close after End cannot replace a required open.
        Bar[] bars = Enumerable.Range(-1, 5).Where(i => i != missing).Select(i => Candle(i)).ToArray();
        var run = await SnapshotAsync(bars);
        await Assert.ThrowsAsync<InvalidDataException>(() => new BacktestNode().RunHistoricalAsync(run));
    }

    [Fact]
    public async Task Sparse_quotes_are_valid_but_cannot_supply_an_empty_bounded_candle_stream()
    {
        var run = await SnapshotAsync([], 1, 3);
        var quotes = Quotes(run.Data[0]);
        var sparse = await new BacktestNode().RunHistoricalAsync(run with { Data = [quotes] });
        Assert.Equal(2L, sparse.Count);
        Assert.Equal(2L, sparse.Result.Iterations);

        var bars = run.Data[0] with { Start = At(1), End = At(2) };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new BacktestNode().RunHistoricalAsync(run with { Data = [quotes, bars] }));
    }

    [Fact]
    public async Task Close_exactly_at_start_is_not_an_open_ended_candle_input()
    {
        var run = await SnapshotAsync([Candle(-1)], 0, 1);
        var bars = run.Data[0];
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new BacktestNode().RunHistoricalAsync(run with { End = null, Data = [bars, Quotes(bars)] }));
    }

    [Fact]
    public async Task Missing_slot_in_the_configured_warmup_is_refused_before_any_strategy_consumes_it()
    {
        var run = await SnapshotAsync([Candle(0), Candle(2), Candle(3)]);
        run = run with { Start = At(2), End = At(4) };
        var activeOnly = await new BacktestNode().RunHistoricalAsync(run);
        Assert.Equal(2L, activeOnly.Count);

        var earlier = run.Data[0] with { Start = At(0) };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new BacktestNode().RunHistoricalAsync(run with { Data = [earlier] }));
    }

    [Theory]
    [InlineData(3, 4)]
    [InlineData(4, 3)]
    public async Task Explicit_stream_start_and_earlier_end_bound_the_required_slots_including_zero_volume(int runEnd, int dataEnd)
    {
        var run = await SnapshotAsync([Candle(1), Candle(2, volume: 0)]);
        var bars = run.Data[0] with { Start = At(1), End = At(dataEnd) };
        var actual = await new BacktestNode().RunHistoricalAsync(run with { End = At(runEnd), Data = [bars] });
        Assert.Equal(2L, actual.Count);
        Assert.Equal(2L, actual.Result.Iterations);
        Assert.Equal(0L, actual.WarmupCount);
    }

    [Fact]
    public async Task Unequal_native_intervals_require_only_complete_UTC_slots_and_ignore_partial_edges()
    {
        var run = await SnapshotAsync([
            Candle(0, 2), Candle(2, 2), Candle(4, 2), Candle(6, 2),
            Candle(0, 3), Candle(3, 3), Candle(6, 3),
        ]);
        var two = run.Data[0] with { CandleSeries = Series(2) };
        var three = run.Data[0] with { CandleSeries = Series(3) };
        // [1,7) contains [2,4), [4,6) and [3,6). Both series close together at minute six.
        var actual = await new BacktestNode().RunHistoricalAsync(run with
        {
            Start = At(1), End = At(7), Data = [three, two], ChunkSize = 1,
        });
        Assert.Equal(3L, actual.Count);
        Assert.Equal(3L, actual.Result.Iterations);
    }

    [Fact]
    public async Task A_short_tail_needs_no_synthetic_bar_and_complete_finer_bars_cannot_replace_the_native_series()
    {
        var run = await SnapshotAsync([Candle(0), Candle(1), Candle(2)]);
        var one = run.Data[0];
        var three = one with { CandleSeries = Series(3) };
        var tail = await new BacktestNode().RunHistoricalAsync(run with { End = At(2), Data = [one, three] });
        Assert.Equal(2L, tail.Count);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new BacktestNode().RunHistoricalAsync(run with { Data = [one, three] }));
    }
}
