using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

public sealed class HistoricalReplayTests : IDisposable
{
    private static readonly UnixNanos Start = new(1_797_206_400_000_000_000);
    private static readonly UnixNanos End = new(Start.Value + UnixNanos.NanosPerMinute);
    private static readonly string[] Kinds = ["bars", "trades", "book_deltas", "book_depth", "quotes", "funding"];
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bytex-historical-");

    public void Dispose() => _root.Delete(recursive: true);

    private async Task<BacktestRunConfig> SnapshotAsync(string change)
    {
        string source = Path.Combine(_root.FullName, change, "source");
        string snapshot = Path.Combine(_root.FullName, change, "snapshot");
        var archive = new MarketArchive(source);
        var instrument = TestInstruments.Perp();
        var key = instrument.Id;
        var series = new CandleSeries(key, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        await archive.WriteInstrumentsAsync([instrument]);

        Price P(decimal price) => instrument.MakePrice(price);
        Quantity Q(decimal size) => instrument.MakeQuantity(size);
        var arrived = change == "on-time" ? End : new UnixNanos(End.Value + 180_000_000);
        var bar = new Bar(series, P(100), P(104), P(98), P(change == "bars" ? 102 : 101), Q(5), End, arrived);
        // This candle closes at Start, so its open precedes the requested one-minute range.
        await archive.WriteBarsAsync([bar with { EventTime = Start, CreatedTime = Start, Volume = Q(change == "outside" ? 12 : 7) }]);
        await archive.WriteBarsAsync([bar]);

        var later = new UnixNanos(End.Value + 1);
        await archive.WriteAsync(
        [
            new QuoteTick(key, P(99), P(101), Q(change == "quotes" ? 4 : 3), Q(2), Start, Start),
            new TradeTick(key, P(100), Q(change == "trades" ? 2 : 1), AggressorSide.Buyer, new TradeId("T7"), End, arrived),
            new TradeTick(key, P(100), Q(change == "outside" ? 5 : 6), AggressorSide.Buyer, new TradeId("T8"), later, later),
            new FundingRateUpdate(key, change == "funding" ? 0.002m : 0.001m, null, End, arrived),
            new OrderBookDepth(key, [new(P(99), Q(2), change == "book_depth" ? 3 : 2)], [new(P(101), Q(3))],
                RecordFlags.Snapshot, 7, End, arrived),
            new OrderBookDelta(key, BookAction.Update, new BookOrder(OrderSide.Buy, P(99), Q(change == "book_deltas" ? 6 : 5), 42),
                RecordFlags.Last, 8, End, arrived)
        ]);

        string pin = await ArchiveSnapshot.CreateAsync(source, snapshot);
        return new BacktestRunConfig
        {
            Start = Start, End = End,
            Venues = [new BacktestVenueConfig
            {
                Venue = "SIM", AccountType = AccountType.Margin, BookType = BookType.L2,
                StartingBalances = ["10000 USDT"], FillModelSeed = 17
            }],
            Data = Kinds.Select(kind => new BacktestDataConfig
            {
                CatalogPath = snapshot, CatalogRevision = pin, DataKind = kind,
                CandleSeries = kind == "bars" ? series : null, MarketKey = kind == "bars" ? null : key
            }).ToArray()
        };
    }

    [Fact]
    public async Task Pinned_dispatch_uses_exchange_bounds_and_separates_data_from_configuration()
    {
        var node = new BacktestNode();
        var run = await SnapshotAsync("original");
        var baseline = await node.RunHistoricalAsync(run);
        Assert.Equal(6L, baseline.Count);
        Assert.Equal(0L, baseline.WarmupCount);
        Assert.Equal(6L, baseline.Result.Iterations);
        Assert.Equal(End, baseline.Result.BacktestEnd);
        // Independent wire digest for the opening quote, then funding, candle, trade, snapshot
        // and delta at End. Five of those records physically arrived after the requested end.
        Assert.Equal("30AC0F69AB8C4E0585EC64F128A5D3A292F26D6A0311D5B882D295DCBE45D8F2", baseline.DataSha256);

        var reversed = await node.RunHistoricalAsync(run with { Data = run.Data.Reverse().ToArray() });
        Assert.Equal(baseline.DataSha256, reversed.DataSha256);
        Assert.Equal(baseline.ConfigurationSha256, reversed.ConfigurationSha256);
        Assert.Equal(baseline.Result.Iterations, reversed.Result.Iterations);

        var newSeed = await node.RunHistoricalAsync(run with { Venues = [run.Venues.Single() with { FillModelSeed = 18 }] });
        Assert.Equal(baseline.DataSha256, newSeed.DataSha256);
        Assert.NotEqual(baseline.ConfigurationSha256, newSeed.ConfigurationSha256);

        foreach (string change in new[] { "outside", "on-time" })
        {
            var alternative = await SnapshotAsync(change);
            Assert.NotEqual(run.Data[0].CatalogRevision, alternative.Data[0].CatalogRevision);
            var replay = await node.RunHistoricalAsync(alternative);
            Assert.Equal(baseline.Count, replay.Count);
            Assert.Equal(baseline.DataSha256, replay.DataSha256);
            Assert.Equal(baseline.ConfigurationSha256, replay.ConfigurationSha256);
        }

        foreach (string kind in Kinds)
        {
            var changed = await node.RunHistoricalAsync(await SnapshotAsync(kind));
            Assert.Equal(baseline.Count, changed.Count);
            Assert.Equal(baseline.ConfigurationSha256, changed.ConfigurationSha256);
            Assert.NotEqual(baseline.DataSha256, changed.DataSha256);
        }
    }

    [Fact]
    public async Task Every_stream_requires_the_correct_pin_even_when_siblings_are_pinned()
    {
        var run = await SnapshotAsync("pins");
        foreach (string? invalid in new string?[] { null, new string('A', 64) })
        {
            var streams = run.Data.ToArray();
            streams[^1] = streams[^1] with { CatalogRevision = invalid };
            await Assert.ThrowsAsync<InvalidOperationException>(() => new BacktestNode().RunHistoricalAsync(run with { Data = streams }));
        }
    }

    [Fact]
    public async Task Non_bar_stream_with_candle_series_and_mismatched_bar_market_are_rejected_upfront()
    {
        var run = await SnapshotAsync("stream-mismatch");
        var barStream = run.Data.Single(d => d.DataKind == "bars");
        var quoteStream = run.Data.Single(d => d.DataKind == "quotes");
        var otherMarket = new MarketKey(new Symbol("ETHUSDT-PERP"), barStream.CandleSeries!.Value.MarketKey.Venue);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new BacktestNode().RunHistoricalAsync(run with { Data = [quoteStream with { CandleSeries = barStream.CandleSeries }] }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new BacktestNode().RunHistoricalAsync(run with { Data = [barStream with { MarketKey = otherMarket }] }));
    }
}
