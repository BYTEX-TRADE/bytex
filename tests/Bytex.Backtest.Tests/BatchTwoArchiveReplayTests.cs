using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

public sealed class BatchTwoArchiveReplayTests
{
    [Fact]
    public async Task Captured_book_events_produce_identical_historical_dispatch_after_repacking()
    {
        var root = Directory.CreateTempSubdirectory("bytex-causal-replay-");
        try
        {
            var archive = new MarketArchive(Path.Combine(root.FullName, "source"));
            var instrument = TestInstruments.Perp();
            var key = instrument.Id;
            await archive.WriteInstrumentsAsync([instrument]);
            UnixNanos time = UnixNanos.FromMilliseconds(1_750_000_000_000);
            var bid = new BookOrder(OrderSide.Buy, instrument.MakePrice(99m), instrument.MakeQuantity(2m), 24);
            var add = new OrderBookDelta(key, BookAction.Add, bid, RecordFlags.None, 1, time, time.AddNanos(10));
            var remove = new OrderBookDelta(key, BookAction.Delete, bid, RecordFlags.Last, 2, time, time.AddNanos(20));
            await archive.WriteOrderBookDeltasAsync([remove]);
            await archive.WriteOrderBookDeltasAsync([add]);

            async Task<BacktestRunConfig> Pin(string name)
            {
                string path = Path.Combine(root.FullName, name);
                string revision = await ArchiveSnapshot.CreateAsync(Path.Combine(root.FullName, "source"), path);
                return new BacktestRunConfig
                {
                    Start = time, End = time.AddNanos(30),
                    Venues = [new BacktestVenueConfig
                    {
                        Venue = "SIM", AccountType = AccountType.Margin, BookType = BookType.L2,
                        StartingBalances = ["10000 USDT"], FillModelSeed = 17,
                    }],
                    Data = [new BacktestDataConfig
                    {
                        DataKind = "book_deltas", CatalogPath = path, CatalogRevision = revision, MarketKey = key,
                    }],
                };
            }

            var before = await Pin("initial");
            Assert.Equal(2, await archive.ConsolidateAsync("book_deltas", key.Value));
            var after = await Pin("compacted");
            var first = await new BacktestNode().RunHistoricalAsync(before);
            var second = await new BacktestNode().RunHistoricalAsync(after);
            Assert.Equal(2L, first.Count);
            Assert.Equal(2L, second.Result.Iterations);
            Assert.Equal(first.DataSha256, second.DataSha256);
            Assert.Equal(first.Result.BacktestEnd, second.Result.BacktestEnd);
            foreach (var run in new[] { before, after })
            {
                var store = new MarketArchive(run.Data.Single().CatalogPath!);
                OrderBook book = new(key, BookType.L2);
                var rows = await store.ReadByEventTimeAsync("book_deltas", key, null, time, time);
                foreach (var row in rows.Cast<OrderBookDelta>()) { book.Apply(row); }
                Assert.Null(book.BestBidPrice);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
