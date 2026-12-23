using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Data.Tests.Support;
using Parquet.Serialization;
using Parquet.Serialization.Attributes;

namespace Bytex.Data.Tests;

public sealed class ArchiveEdgeTests
{
    [Fact]
    public async Task Check_names_each_bad_segment_and_checks_the_rest_once()
    {
        IObjectStore store = new MemoryObjectStore();
        MarketArchive archive = new(store, 1);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1), Sample.Quote(2), Sample.Quote(3), Sample.Quote(4)]);
        await archive.WriteQuoteTicksAsync([Sample.Quote(4, 100m)]);
        var segments = archive.Segments("quotes", Sample.Btc.Value);
        await store.WriteTextAsync(segments[0].ObjectKey, "corrupt");
        store.Delete(segments[1].ObjectKey);
        Probe probe = new(store, segments[2].ObjectKey);
        var problems = new MarketArchive(probe).Check();
        Assert.Equal(4, problems.Count);
        foreach (var segment in segments.Take(3))
        {
            Assert.Contains(problems, p => p.File == Path.GetFileName(segment.ObjectKey));
        }
        Assert.Contains(problems, p => p.Detail.Contains("overlap", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.File == "manifest");
        Assert.Equal(segments.Count, probe.Reads.Count);
        Assert.All(probe.Reads.Values, count => Assert.Equal(1, count));
    }

    private sealed class Probe(IObjectStore inner, string refused) : IObjectStore
    {
        public Dictionary<string, int> Reads { get; } = new(StringComparer.Ordinal);
        public string Location => inner.Location;
        public IReadOnlyList<StoredObject> List(string prefix) => inner.List(prefix);
        public bool Exists(string key) => inner.Exists(key);
        public void Delete(string key) => throw new NotSupportedException();
        public void Move(string fromKey, string toKey) => throw new NotSupportedException();
        public string ReadText(string key) => inner.ReadText(key);
        public Task WriteTextAsync(string key, string text, CancellationToken ct = default) => throw new NotSupportedException();
        public Task WriteAsync(string key, Func<Stream, Task> write, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default)
        {
            Reads[key] = Reads.GetValueOrDefault(key) + 1;
            return key == refused ? throw new InvalidOperationException("NoSuchKey") : inner.OpenReadAsync(key, ct);
        }
    }

    [Theory]
    [InlineData("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/not-an-origin")]
    [InlineData("bx-candle:v2/BINANCE/BTCUSDT/minute/999999999999999999999/last/provider")]
    public async Task Invalid_candle_directories_do_not_hide_another_stream(string key)
    {
        IObjectStore store = new MemoryObjectStore();
        MarketArchive archive = new(store);
        await store.WriteTextAsync($"bars/{ObjectKeyCodec.Encode(key)}/commits/{Guid.NewGuid():N}.json", "{}");
        await archive.WriteTradeTicksAsync([Sample.Trade(42)]);
        var segment = Assert.Single(archive.Segments("trades", Sample.Btc.Value));
        store.Delete(segment.ObjectKey);
        var problems = archive.Check();
        Assert.Contains(problems, p => p.Kind == "bars" && p.Key == key && p.File == "manifest");
        Assert.Contains(problems, p => p.Kind == "trades" && p.File == Path.GetFileName(segment.ObjectKey));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(24)]
    public async Task Ties_do_not_cause_overlap_on_write_or_consolidation(int burst)
    {
        MemoryObjectStore store = new();
        MarketArchive archive = new(store, 10);
        QuoteTick[] quotes = [.. Enumerable.Range(0, 8).Select(i => Sample.Quote(i)),
            .. Enumerable.Range(0, burst).Select(i => Sample.Quote(8, 100m + i)), Sample.Quote(9)];
        await archive.WriteQuoteTicksAsync(quotes);
        await Check();
        Assert.Equal(quotes.Length, await archive.ConsolidateAsync("quotes", Sample.Btc.Value));
        await Check();

        async Task Check()
        {
            Assert.Empty(archive.Check());
            var segments = archive.Segments("quotes", Sample.Btc.Value);
            Assert.Equal(8, segments[0].Rows);
            Assert.All(segments, s => Assert.InRange(s.Rows, 1, 10));
            Assert.Equal(quotes, await archive.QuoteTicksAsync(Sample.Btc));

            MarketArchive reopened = new(store);
            Assert.Empty(reopened.Check());
            List<QuoteTick> streamed = [];
            await foreach (QuoteTick item in reopened.StreamQuoteTicksAsync(Sample.Btc)) { streamed.Add(item); }
            Assert.Equal(quotes, streamed);
        }
    }

    [Fact]
    public async Task Cancelling_a_buffered_enumerator_stops_the_next_row()
    {
        MarketArchive archive = new(new MemoryObjectStore());
        await archive.WriteQuoteTicksAsync([Sample.Quote(1), Sample.Quote(2)]);
        using CancellationTokenSource stop = new();
        await using var cursor = archive.StreamQuoteTicksAsync(Sample.Btc).GetAsyncEnumerator(stop.Token);
        Assert.True(await cursor.MoveNextAsync());
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cursor.MoveNextAsync().AsTask());
    }

    [Fact]
    public async Task The_maximum_timestamp_is_still_a_range()
    {
        MarketArchive archive = new(new MemoryObjectStore());
        await archive.WriteQuoteTicksAsync([Sample.Quote(1) with { EventTime = UnixNanos.MaxValue, CreatedTime = UnixNanos.MaxValue }]);
        var entry = Assert.Single(archive.Entries());
        Assert.Equal(1, entry.FileCount);
        Assert.Equal(UnixNanos.MaxValue, entry.Start);
        Assert.Equal(UnixNanos.MaxValue, entry.End);
    }

    [Fact]
    public void Empty_optional_cells_use_defaults_but_a_missing_required_price_fails()
    {
        using TempDirectory temp = new();
        string path = temp.WriteLines("defaults.csv",
            "timestamp,open,high,low,close,volume,bid,ask,bid_size,ask_size,price,size,trade_id",
            "2024-01-01T00:00:00Z,10,12,9,11, ,10,11,, ,10,1,");
        var instrument = TestInstruments.BtcUsdt();
        Assert.Equal(0m, Assert.Single(CsvLoader.LoadBars(path, instrument, Sample.BtcMinute)).Volume.Value);
        var quote = Assert.Single(CsvLoader.LoadQuoteTicks(path, instrument));
        Assert.Equal(1m, quote.BidSize.Value);
        Assert.Equal(1m, quote.AskSize.Value);
        Assert.Equal("1", Assert.Single(CsvLoader.LoadTradeTicks(path, instrument)).TradeId.Value);
        string bad = temp.WriteLines("bad.csv", "timestamp,price,size", "2024-01-01T00:00:00Z,,1");
        Assert.Throws<FormatException>(() => CsvLoader.LoadTradeTicks(bad, instrument));
    }

    [Fact]
    public async Task Overlapping_writers_publish_their_own_complete_bytes()
    {
        using TempDirectory temp = new();
        LocalObjectStore store = new(temp.Root);
        await store.WriteAsync("item", async outer =>
        {
            await outer.WriteAsync("one"u8.ToArray());
            await new LocalObjectStore(temp.Root).WriteTextAsync("item", "two");
            Assert.Equal("two", store.ReadText("item"));
            await outer.WriteAsync("-finished"u8.ToArray());
        });
        Assert.Equal("one-finished", store.ReadText("item"));
        Assert.Single(Directory.GetFiles(temp.Root));
    }

    [Fact]
    public void Deleting_an_absent_nested_key_creates_nothing()
    {
        using TempDirectory temp = new();
        LocalObjectStore store = new(temp.Root);
        store.Delete("quotes/absent/x.parquet");
        Assert.Empty(Directory.GetFileSystemEntries(temp.Root));
    }

    public sealed class ScaledQuote
    {
        public long TsEvent { get; set; }
        public long TsInit { get; set; }
        [ParquetDecimal(18, 2)] public decimal Bid { get; set; }
        [ParquetDecimal(18, 2)] public decimal Ask { get; set; }
        public decimal BidSize { get; set; }
        public decimal AskSize { get; set; }
        public byte PricePrecision { get; set; }
        public byte SizePrecision { get; set; }
    }

    [Fact]
    public async Task Legacy_decimal_padding_preserves_values_and_precision()
    {
        IObjectStore source = new MemoryObjectStore();
        IObjectStore target = new MemoryObjectStore();
        ScaledQuote row = new() { TsEvent = 1, TsInit = 2, Bid = 100.50m, Ask = 101.00m,
            BidSize = 1m, AskSize = 2m, PricePrecision = 2, SizePrecision = 3 };
        await source.WriteAsync("quotes/BTCUSDT.BINANCE/2-2.parquet", stream => ParquetSerializer.SerializeAsync(new[] { row }, stream));
        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(source, target));
        var quote = Assert.Single(await new MarketArchive(target).QuoteTicksAsync(Sample.Btc));
        Assert.Equal((1L, 2L), (quote.EventTime.Value, quote.CreatedTime.Value));
        Assert.Equal((100.5m, 101m, 1m, 2m), (quote.Bid.Value, quote.Ask.Value, quote.BidSize.Value, quote.AskSize.Value));
        Assert.Equal((2, 3), ((int)quote.Bid.Precision, (int)quote.BidSize.Precision));
    }
}
