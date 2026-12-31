using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Data.Tests.Support;
using Parquet.Serialization;

namespace Bytex.Data.Tests;

public sealed class BatchTwoArchiveTests
{
    private static void AssertClosedBid(IReadOnlyList<OrderBookDelta> rows)
    {
        OrderBook book = new(Sample.Btc, BookType.L2);
        foreach (var row in rows) { book.Apply(row); }
        Assert.Null(book.BestBidPrice);
        Assert.Equal(new[] { BookAction.Add, BookAction.Delete }, rows.TakeLast(2).Select(d => d.Action));
    }

    [Fact]
    public async Task Issue3581_Streaming_preserves_publication_order_at_a_shared_boundary()
    {
        var archive = new MarketArchive(new MemoryObjectStore());
        await archive.WriteOrderBookDeltasAsync([Sample.Delta(4, 2)]);
        await archive.WriteOrderBookDeltasAsync([OrderBookDelta.Clear(Sample.Btc, 1, Sample.At(0), Sample.At(0)),
            Sample.Delta(4, 3, BookAction.Delete)]);
        foreach (UnixNanos? start in new UnixNanos?[] { null, Sample.At(4) })
        {
            List<OrderBookDelta> rows = [];
            await foreach (var row in archive.StreamOrderBookDeltasAsync(Sample.Btc, start)) { rows.Add(row); }
            Assert.Equal(await archive.OrderBookDeltasAsync(Sample.Btc, start), rows);
            AssertClosedBid(rows);
        }
    }

    [Fact]
    public async Task Issue5996_Exchange_ties_follow_capture_time_before_and_after_compaction()
    {
        var archive = new MarketArchive(new MemoryObjectStore());
        var add = Sample.Delta(1, 1);
        var remove = Sample.Delta(2, 2, BookAction.Delete) with { EventTime = add.EventTime };
        await archive.WriteOrderBookDeltasAsync([remove]);
        await archive.WriteOrderBookDeltasAsync([add]);
        async Task<OrderBookDelta[]> Read() => (await archive.ReadByEventTimeAsync("book_deltas", Sample.Btc, null,
            add.EventTime, add.EventTime)).Cast<OrderBookDelta>().ToArray();
        var before = await Read();
        Assert.Equal(2, await archive.ConsolidateAsync("book_deltas", Sample.Btc.Value));
        var after = await Read();
        AssertClosedBid(after);
        AssertClosedBid(before);
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Issue3595_Migration_moves_cut_before_the_last_timestamp_group()
    {
        IObjectStore legacy = new MemoryObjectStore(), target = new MemoryObjectStore();
        var rows = Enumerable.Range(0, 100001).Select(index => new LegacyArchiveMigrationTests.LegacyQuote
        {
            TsEvent = index, TsInit = Math.Min(99999, index), Bid = 1m, Ask = 2m, BidSize = 1, AskSize = 1,
        }).ToArray();
        await legacy.WriteAsync("quotes/BTCUSDT.BINANCE/one.parquet", stream => ParquetSerializer.SerializeAsync(rows, stream));
        await LegacyArchiveMigration.ConvertAsync(legacy, target);
        var archive = new MarketArchive(target);
        var ticks = await archive.QuoteTicksAsync(Sample.Btc);
        Assert.Equal(rows.Select(row => row.TsEvent), ticks.Select(row => row.EventTime.Value));
        Assert.Equal(new[] { 99999, 2 }, archive.Segments("quotes", Sample.Btc.Value).Select(s => s.Rows));
        Assert.Empty(archive.Check());
    }

    [Fact]
    public async Task Issue4908_Legacy_lowercase_and_uppercase_escape_spellings_recover_the_same_symbol()
    {
        static async Task<string> Restore(string symbol)
        {
            IObjectStore source = new MemoryObjectStore(), target = new MemoryObjectStore();
            var ticks = new[] { MarketArchive.QuoteRow.From(Sample.Quote(7)) };
            await source.WriteAsync($"quotes/{symbol}.BINANCE/tick.parquet", stream => ParquetSerializer.SerializeAsync(ticks, stream));
            await LegacyArchiveMigration.ConvertAsync(source, target);
            return Assert.Single(new MarketArchive(target).QuoteTickInstruments()).Value;
        }
        var canonical = await Restore("BTC%2FUSDT");
        Assert.DoesNotContain("%252F", canonical);
        Assert.Equal(canonical, await Restore("BTC%2fUSDT"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3606_Broken_receipt_members_are_identified_before_exposing_a_reader(bool duplicate)
    {
        using TempDirectory folder = new();
        var file = new { Key = "instruments/btc.json", Bytes = 10L, Sha256 = new string('A', 64) };
        var files = new[] { file, duplicate ? file : null };
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(files)));
        await File.WriteAllTextAsync(Path.Combine(folder.Root, "snapshot.json"), JsonSerializer.Serialize(new { Format = 1, Revision = revision, Files = files }));
        var error = Assert.Throws<InvalidDataException>(() => new MarketArchive(folder.Root));
        Assert.Contains("index 1", error.Message);
    }

    [Fact]
    public async Task Issue4723_Malformed_empty_spans_block_snapshot_publication()
    {
        using TempDirectory root = new();
        var source = Path.Combine(root.Root, "source");
        var target = Path.Combine(root.Root, "copy");
        var store = new LocalObjectStore(source);
        await new MarketArchive(store).WriteBarsAsync([Sample.Bar(5)]);
        string key = $"bars/{ObjectKeyCodec.Encode(Sample.BtcMinute.ToString())}/empty-spans.json";
        await store.WriteTextAsync(key, "[{");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveSnapshot.CreateAsync(source, target));
        Assert.Contains(key, error.Message);
        Assert.False(File.Exists(Path.Combine(target, "snapshot.json")));
        await store.WriteTextAsync(key, "[]");
        var revision = await ArchiveSnapshot.CreateAsync(source, target);
        Assert.Equal(revision, new MarketArchive(target).SnapshotRevision);
    }

    [Fact]
    public async Task Issue4731_Range_order_is_checked_independently_of_overlap()
    {
        IObjectStore store = new MemoryObjectStore();
        var archive = new MarketArchive(store, 1);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1), Sample.Quote(2)]);
        Assert.Empty(archive.Check());
        string key = Assert.Single(store.List("quotes"), r => r.Key.Contains("/commits/", StringComparison.Ordinal)).Key;
        var manifest = JsonNode.Parse(store.ReadText(key))!;
        var segments = manifest["Segments"]!.AsArray();
        var last = segments[1]!;
        segments.RemoveAt(1);
        segments.Insert(0, last);
        segments[0]!["Ordinal"] = 0;
        segments[1]!["Ordinal"] = 1;
        await store.WriteTextAsync(key, manifest.ToJsonString());
        Assert.Contains(archive.Check(), p => p.File == "manifest");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4896_Integrity_check_identifies_the_bad_definition(bool malformed)
    {
        IObjectStore store = new MemoryObjectStore();
        var archive = new MarketArchive(store);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1)]);
        await archive.WriteInstrumentsAsync([TestInstruments.BtcUsdt()]);
        Assert.Empty(archive.Check());
        var key = Assert.Single(store.List("instruments")).Key;
        await store.WriteTextAsync(key, malformed ? "{" : store.ReadText(key).Replace("BTCUSDT", "ETHUSDT", StringComparison.Ordinal));
        var problem = Assert.Single(archive.Check());
        Assert.Equal(key, problem.Key);
        Assert.Single(await archive.QuoteTicksAsync(Sample.Btc));
    }

    [Theory]
    [InlineData("assetClass")]
    [InlineData("instrumentClass")]
    [InlineData("optionKind")]
    [InlineData("marginSource")]
    [InlineData("currencyDefinitions")]
    public void Issue4898_Invalid_enums_and_unused_currency_definitions_are_rejected(string field)
    {
        var original = TestInstruments.BtcUsdt();
        string json = InstrumentJson.Serialize(original);
        Assert.Equal(original.Id, InstrumentJson.Deserialize(json).Id);
        var obj = JsonNode.Parse(json)!;
        if (field == "currencyDefinitions")
        {
            obj[field] = JsonNode.Parse("""{"BAD_CCY":{"precision":25,"isoCode":999,"name":"X","type":1}}""");
        }
        else { obj[field] = 933; }
        var error = Record.Exception(() => InstrumentJson.Deserialize(obj.ToJsonString()));
        Assert.True(error is JsonException or FormatException, $"Invalid {field} was accepted or not diagnosed: {error}");
        Assert.Null(Currency.Find("BAD_CCY"));
    }

    [Theory]
    [InlineData("10,8,11,10")]
    [InlineData("13,12,8,10")]
    [InlineData("10,12,8,7")]
    public void Issue5175_Csv_bars_must_fit_the_high_low_range(string prices)
    {
        using TempDirectory folder = new();
        string FileFor(string name, string ohlc) => folder.WriteLines(name, "timestamp,open,high,low,close,volume",
            $"2024-01-01T00:00:00Z,{ohlc},2");
        var instrument = TestInstruments.BtcUsdt();
        Assert.Throws<FormatException>(() => CsvLoader.LoadBars(FileFor("bad.csv", prices), instrument, Sample.BtcMinute));
        var bar = Assert.Single(CsvLoader.LoadBars(FileFor("ok.csv", "10,12,8,11"), instrument, Sample.BtcMinute));
        Assert.Equal((10m, 12m, 8m, 11m), (bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value));
    }

    [Theory]
    [InlineData("action")]
    [InlineData("side")]
    [InlineData("id")]
    [InlineData("sequence")]
    public void Issue5248_Delta_fields_are_checked_before_conversion(string field)
    {
        var row = MarketArchive.DeltaRow.From(Sample.Delta(7, 42));
        if (field == "action") { row.Action = 99; }
        if (field == "side") { row.Side = 99; }
        if (field == "id") { row.OrderId = -1; }
        if (field == "sequence") { row.Sequence = -10; }
        Assert.Throws<InvalidDataException>(() => row.ToDelta(Sample.Btc));
        var clear = OrderBookDelta.Clear(Sample.Btc, 0, Sample.At(7), Sample.At(7));
        Assert.Equal(clear, MarketArchive.DeltaRow.From(clear).ToDelta(Sample.Btc));
    }

    [Fact]
    public async Task Issue5667_A_broken_manifest_is_isolated_from_recovery_of_other_streams()
    {
        IObjectStore store = new MemoryObjectStore();
        MarketArchive archive = new(store);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1)]);
        await archive.WriteQuoteTicksAsync([Sample.Quote(2)]);
        await archive.ConsolidateAsync("quotes", Sample.Btc.Value);
        await archive.WriteBarsAsync([Sample.Bar(1)]);
        string key = Assert.Single(store.List("bars"), o => o.Key.Contains("/commits/", StringComparison.Ordinal)).Key;
        await store.WriteTextAsync(key, "{");
        var results = archive.RecoveryObjects();
        Assert.Equal(2, results.Count(o => o.State == "superseded"));
        var damaged = Assert.Single(results, o => o.State == "invalid-manifest");
        Assert.StartsWith(damaged.ObjectKey + "/commits/", key);
        Assert.DoesNotContain(results, item => item.State == "uncommitted");
    }

    public sealed class EarlierDelta
    {
        public long EventTime { get; set; }
        public long CreatedTime { get; set; }
        public int Action { get; set; }
        public int Side { get; set; }
        public decimal Price { get; set; }
        public decimal Size { get; set; }
        public long OrderId { get; set; }
        public byte Flags { get; set; }
        public long Sequence { get; set; }
        public byte PricePrecision { get; set; }
        public byte SizePrecision { get; set; }
    }

    [Fact]
    public async Task ArchiveRejectsSideLessLevelDeletesEvenWithAnOrderId()
    {
        var archive = new MarketArchive(new MemoryObjectStore());
        var remove = Sample.Delta(20, 2, BookAction.Delete, side: default, orderId: 42, flags: RecordFlags.None);
        OrderBook book = new(Sample.Btc, BookType.L2);
        Assert.Throws<ArgumentOutOfRangeException>(() => book.Apply(remove));

        await archive.WriteOrderBookDeltasAsync([remove]);
        await Assert.ThrowsAsync<InvalidDataException>(() => archive.OrderBookDeltasAsync(Sample.Btc));
        Assert.Contains("side 0", Assert.Single(archive.Check()).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ArchiveRoundTripsSideLessL3DeletesByOrderId()
    {
        var archive = new MarketArchive(new MemoryObjectStore());
        var add = Sample.Delta(10, 1, orderId: ulong.MaxValue, flags: RecordFlags.MarketByOrder);
        var remove = Sample.Delta(20, 2, BookAction.Delete, flags: RecordFlags.MarketByOrder) with
        {
            Order = new BookOrder(default, default, default, add.Order.OrderId),
        };
        OrderBook book = new(Sample.Btc, BookType.L3);
        book.Apply(add);
        book.Apply(remove);
        Assert.Empty(book.Bids());

        await archive.WriteOrderBookDeltasAsync([add]);
        await archive.WriteOrderBookDeltasAsync([remove]);
        Assert.Empty(archive.Check());
        Assert.Equal([add, remove], await archive.OrderBookDeltasAsync(Sample.Btc));
        Assert.Equal(2, await archive.ConsolidateAsync("book_deltas", Sample.Btc.Value));
        await foreach (var delta in archive.StreamOrderBookDeltasAsync(Sample.Btc)) { book.Apply(delta); }
        Assert.Empty(book.Bids());
        Assert.Equal(2UL, book.Sequence);
    }

    [Fact]
    public async Task Archive_accepts_existing_book_segments_without_unsigned_extension()
    {
        IObjectStore storage = new MemoryObjectStore();
        string prefix = "book_deltas/" + ObjectKeyCodec.Encode(Sample.Btc.Value);
        ArchiveJournal journal = new(storage);
        var original = new EarlierDelta
        {
            EventTime = 20, CreatedTime = 30, Action = (int)BookAction.Add, Side = (int)OrderSide.Buy,
            Price = 100.12m, Size = 0.05m, OrderId = 987, Sequence = 55, PricePrecision = 2, SizePrecision = 3,
        };
        var segment = await journal.StageAsync(prefix, 30, 30, 1, 0,
            stream => ParquetSerializer.SerializeAsync(new[] { original }, stream), default);
        await journal.PublishAsync(prefix, [segment], [], default);
        var archive = new MarketArchive(storage);
        var restored = Assert.Single(await archive.OrderBookDeltasAsync(Sample.Btc));
        Assert.Equal((987UL, 55UL, 100.12m, 0.05m), (restored.Order.OrderId, restored.Sequence, restored.Order.Price.Value, restored.Order.Size.Value));
        Assert.Empty(archive.Check());
    }

    [Fact]
    public async Task Book_identifiers_require_provenance_for_the_sign_bit()
    {
        IObjectStore storage = new MemoryObjectStore();
        MarketArchive archive = new(storage);
        var order = new BookOrder(OrderSide.Buy, new Price(1m, 0), new Quantity(1m, 0), ulong.MaxValue);
        var delta = new OrderBookDelta(Sample.Btc, BookAction.Add, order, 0, 1UL << 63, Sample.At(3), Sample.At(3));
        await archive.WriteOrderBookDeltasAsync([delta]);
        Assert.Equal(delta, Assert.Single(await archive.OrderBookDeltasAsync(Sample.Btc)));

        var signed = MarketArchive.DeltaRow.From(delta);
        Assert.Equal(-1L, signed.OrderId);
        Assert.Equal(long.MinValue, signed.Sequence);
        var old = new EarlierDelta
        {
            EventTime = 20, CreatedTime = 30, Action = signed.Action, Side = signed.Side,
            Price = 1, Size = 1, OrderId = signed.OrderId, Sequence = signed.Sequence,
        };
        IObjectStore unmarked = new MemoryObjectStore();
        string prefix = "book_deltas/" + ObjectKeyCodec.Encode(Sample.Btc.Value);
        ArchiveJournal journal = new(unmarked);
        var segment = await journal.StageAsync(prefix, 30, 30, 1, 0,
            stream => ParquetSerializer.SerializeAsync(new[] { old }, stream), default);
        await journal.PublishAsync(prefix, [segment], [], default);
        var damaged = new MarketArchive(unmarked);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => damaged.OrderBookDeltasAsync(Sample.Btc));
        Assert.Contains("unsigned marker", error.Message, StringComparison.Ordinal);

        await damaged.WriteOrderBookDeltasAsync([delta]);
        var before = damaged.Segments("book_deltas", Sample.Btc.Value);
        Assert.Equal(2, before.Count);
        var problem = Assert.Single(damaged.Check());
        Assert.EndsWith(problem.File, segment.ObjectKey, StringComparison.Ordinal);
        Assert.Contains("row 1", problem.Detail, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidDataException>(() => damaged.ConsolidateAsync("book_deltas", Sample.Btc.Value));
        Assert.Equal(before.Select(s => s.ObjectKey), damaged.Segments("book_deltas", Sample.Btc.Value).Select(s => s.ObjectKey));
    }

    [Fact]
    public async Task Ordered_tie_bursts_can_be_consumed_before_opening_later_segments()
    {
        IObjectStore storage = new MemoryObjectStore();
        MarketArchive archive = new(storage, 1);
        await archive.WriteOrderBookDeltasAsync([Sample.Delta(4, 1), Sample.Delta(4, 2)]);
        var segments = archive.Segments("book_deltas", Sample.Btc.Value);
        Assert.Equal(2, segments.Count);
        await storage.WriteTextAsync(segments[1].ObjectKey, "damage in the second file");
        await using var cursor = archive.StreamOrderBookDeltasAsync(Sample.Btc).GetAsyncEnumerator();
        Assert.True(await cursor.MoveNextAsync());
        Assert.Equal(1UL, cursor.Current.Sequence);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await cursor.MoveNextAsync());
    }
}
