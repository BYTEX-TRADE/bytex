using System.Text.Json;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Data;

namespace Bytex.Backtest.Tests;

// Why: a book is state. A run that starts partway through its book data still needs what the earlier updates built,
// or it trades against whatever levels happen to change after the start.
public sealed class BookBeforeStartTests
{
    [Fact]
    public void A_run_started_partway_through_the_book_data_trades_against_the_whole_book()
    {
        using SimHarness sim = SimHarness.Spot();
        MarketOrder? buy = null;
        sim.Book(1000, 100.00m, 100.10m)  // before the start: the best prices
            .Book(2000, 99.00m, 101.00m)  // inside the run: deeper levels only
            .At(2500, s => buy = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Book(3000, 98.00m, 102.00m);

        sim.Engine.Run(Scripted.Ms(1500));

        Assert.Equal(sim.Px(100.10m), sim.SingleFill(buy!).LastPx);
    }

    [Fact]
    public void An_order_placed_before_the_first_update_in_the_run_meets_the_book_as_it_stands()
    {
        using SimHarness sim = SimHarness.Spot();
        MarketOrder? buy = null;
        sim.Book(1000, 100.00m, 100.10m)
            .At(1700, s => buy = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Book(3000, 98.00m, 102.00m);

        sim.Engine.Run(Scripted.Ms(1500));

        Assert.Equal(sim.Px(100.10m), sim.SingleFill(buy!).LastPx);
    }

    [Fact]
    public void The_carried_book_does_not_replace_a_newer_quote()
    {
        using SimHarness sim = SimHarness.Spot();
        MarketOrder? buy = null;
        sim.Book(1000, 90.00m, 90.10m)
            .Quote(1400, 100.00m, 100.10m)  // replaces the book at the venue in a run that sees both
            .At(1700, s => buy = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Book(3000, 89.00m, 91.00m);

        sim.Engine.Run(Scripted.Ms(1500));

        Assert.Equal(OrderStatus.Rejected, buy!.Status);
    }

    [Theory]
    [InlineData(null, BookType.L2, false)]
    [InlineData(1, BookType.L2, false)]
    [InlineData(null, BookType.L3, false)]
    [InlineData(1, BookType.L3, false)]
    [InlineData(null, BookType.L2, true)]
    public async Task A_configured_run_reads_the_book_updates_from_before_its_start(int? chunkSize, BookType subscription, bool overlappingFiles)
    {
        string root = Path.Combine(Path.GetTempPath(), "bytex-book-start-" + Guid.NewGuid().ToString("N"));
        try
        {
            CurrencyPair spot = TestInstruments.Spot();
            MarketArchive catalog = new(root);
            await catalog.WriteInstrumentsAsync([spot]);
            await catalog.WriteOrderBookDeltasAsync(
            [
                .. Scripted.BookLevels(spot, 1000, 100.00m, 100.10m).Deltas,  // before the start: the best prices
                .. Scripted.BookLevels(spot, 2000, 99.00m, 101.00m).Deltas,
                .. Scripted.BookLevels(spot, 3000, 98.00m, 102.00m).Deltas,
            ]);
            if (overlappingFiles)
            {
                // A second file whose rows interleave with the first's, which can be read as a list but not streamed.
                await catalog.WriteOrderBookDeltasAsync(
                [
                    .. Scripted.BookLevels(spot, 900, 99.40m, 100.60m).Deltas,
                    .. Scripted.BookLevels(spot, 1200, 99.50m, 100.50m).Deltas,
                ]);
            }

            BacktestNode node = new();
            node.Registry.AddStrategyProvider(new BuyProvider(spot, subscription));
            BacktestRunConfig run = new()
            {
                Venues = [new BacktestVenueConfig { Venue = spot.Venue.Value, StartingBalances = ["10000 USDT"] }],
                Data = [new BacktestDataConfig { CatalogPath = root, DataKind = "book_deltas", MarketKey = spot.Id }],
                Strategies = [new StrategyDefinition(BuyProvider.ProviderId, "buy", JsonSerializer.SerializeToElement(new { }))],
                Start = Scripted.Ms(1500),
                ChunkSize = chunkSize,
            };

            BacktestResult result = await node.RunAsync(run);

            Assert.Equal(100.10m, Assert.Single(result.Fills).LastPx.Value);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_configured_run_does_not_trade_an_older_book_past_a_newer_quote()
    {
        string root = Path.Combine(Path.GetTempPath(), "bytex-book-start-" + Guid.NewGuid().ToString("N"));
        try
        {
            CurrencyPair spot = TestInstruments.Spot();
            MarketArchive catalog = new(root);
            await catalog.WriteInstrumentsAsync([spot]);
            await catalog.WriteOrderBookDeltasAsync(
            [
                .. Scripted.BookLevels(spot, 1000, 90.00m, 90.10m).Deltas,
                .. Scripted.BookLevels(spot, 3000, 89.00m, 91.00m).Deltas,
            ]);
            // Before the start, so the run does not read it.
            await catalog.WriteQuoteTicksAsync(
                [new QuoteTick(spot.Id, spot.MakePrice(100.00m), spot.MakePrice(100.10m), spot.MakeQuantity(5m), spot.MakeQuantity(5m), Scripted.Ms(1400), Scripted.Ms(1400))]);
            BacktestNode node = new();
            node.Registry.AddStrategyProvider(new BuyProvider(spot, BookType.L2));
            BacktestRunConfig run = new()
            {
                Venues = [new BacktestVenueConfig { Venue = spot.Venue.Value, StartingBalances = ["10000 USDT"] }],
                Data =
                [
                    new BacktestDataConfig { CatalogPath = root, DataKind = "book_deltas", MarketKey = spot.Id },
                    new BacktestDataConfig { CatalogPath = root, DataKind = "quotes", MarketKey = spot.Id },
                ],
                Strategies = [new StrategyDefinition(BuyProvider.ProviderId, "buy", JsonSerializer.SerializeToElement(new { }))],
                Start = Scripted.Ms(1500),
                End = Scripted.Ms(4000),
            };

            BacktestResult result = await node.RunAsync(run);

            Assert.Empty(result.Fills);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_later_start_in_a_streaming_run_does_not_show_the_venue_rows_ahead_of_its_clock()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? buy = null;
        sim.Quote(500, 101.00m, 101.10m)
            .At(700, s => buy = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100.50m))))
            .Book(2000, 100.00m, 100.10m);
        sim.Engine.Run(end: Scripted.Ms(1000), streaming: true);

        sim.Engine.Run(Scripted.Ms(3000), Scripted.Ms(4000));

        Assert.Equal(OrderStatus.Accepted, buy!.Status);
    }

    [Fact]
    public async Task A_historical_run_keeps_to_its_pinned_window()
    {
        string root = Path.Combine(Path.GetTempPath(), "bytex-book-start-" + Guid.NewGuid().ToString("N"));
        try
        {
            CurrencyPair spot = TestInstruments.Spot();
            string source = Path.Combine(root, "source");
            MarketArchive catalog = new(source);
            await catalog.WriteInstrumentsAsync([spot]);
            OrderBookDelta Ask(long atMs, decimal price) => new(spot.Id, BookAction.Add,
                new BookOrder(OrderSide.Sell, spot.MakePrice(price), spot.MakeQuantity(5m), (ulong)atMs),
                RecordFlags.Last, (ulong)atMs, Scripted.Ms(atMs), Scripted.Ms(atMs));
            await catalog.WriteAsync([Ask(1000, 100.10m), Ask(2000, 101.00m), Ask(3000, 102.00m)]);
            string snapshot = Path.Combine(root, "snapshot");
            string revision = await ArchiveSnapshot.CreateAsync(source, snapshot);
            BacktestNode node = new();
            node.Registry.AddStrategyProvider(new BuyProvider(spot, BookType.L2));
            BacktestRunConfig run = new()
            {
                Venues = [new BacktestVenueConfig { Venue = spot.Venue.Value, StartingBalances = ["10000 USDT"] }],
                Data = [new BacktestDataConfig { CatalogPath = snapshot, CatalogRevision = revision, DataKind = "book_deltas", MarketKey = spot.Id }],
                Strategies = [new StrategyDefinition(BuyProvider.ProviderId, "buy", JsonSerializer.SerializeToElement(new { }))],
                Start = Scripted.Ms(1500),
                End = Scripted.Ms(4000),
            };

            HistoricalRunResult result = await node.RunHistoricalAsync(run);

            // The row before the start is outside what the run reads and receipts.
            Assert.Equal(101.00m, Assert.Single(result.Result.Fills).LastPx.Value);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class BuyProvider(CurrencyPair spot, BookType subscription) : IStrategyProvider
    {
        public const string ProviderId = "test.buy";

        public string Id => ProviderId;

        public IReadOnlyList<StrategyDescriptor> Describe() => [];

        public ValidationResult Validate(StrategyDefinition definition) => ValidationResult.Valid;

        public Strategy Create(StrategyDefinition definition) => new Buyer(spot, subscription);
    }

    private sealed class Buyer(CurrencyPair spot, BookType subscription) : Strategy(new StrategyConfig { StrategyId = new StrategyId("Buy-001") })
    {
        protected override void OnStart()
        {
            SubscribeOrderBookDeltas(spot.Id, subscription);
            SetTimeAlert("buy", Scripted.Ms(2500), _ => SubmitOrder(OrderFactory.Market(spot.Id, OrderSide.Buy, spot.MakeQuantity(1m))));
        }
    }
}
