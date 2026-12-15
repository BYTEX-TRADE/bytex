using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data.Tests.Support;
using Parquet.Serialization;
using Parquet.Serialization.Attributes;

namespace Bytex.Data.Tests;

public sealed class LegacyArchiveMigrationTests : IDisposable
{
    private readonly TempDirectory _source = new();
    private readonly TempDirectory _target = new();
    public void Dispose() { _source.Dispose(); _target.Dispose(); }

    [Fact]
    public async Task Legacy_timestamps_decimals_and_written_order_survive_and_resume_does_not_duplicate()
    {
        LocalObjectStore source = new(_source.Root);
        const string file = "quotes/BTCUSDT.BINANCE/0-100.parquet";
        LegacyQuote[] rows = [new() { TsEvent = -11, TsInit = -10, Bid = 1.123456789m, Ask = 2.987654321m, BidSize = 1.23456m, AskSize = 9.87654m, PricePrecision = 9, SizePrecision = 5 },
            new() { TsEvent = -9, TsInit = -10, Bid = 3m, Ask = 4m, BidSize = 1m, AskSize = 2m, PricePrecision = 9, SizePrecision = 5 }];
        await source.WriteAsync(file, stream => ParquetSerializer.SerializeAsync(rows, stream));
        byte[] before = await File.ReadAllBytesAsync(Path.Combine(_source.Root, file));
        LocalObjectStore target = new(_target.Root);
        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(source, target));
        MarketArchive archive = new(target);
        var restored = await archive.QuoteTicksAsync(Sample.Btc);
        Assert.Equal(2, restored.Count);
        Assert.Equal(rows.Select(r => r.Bid), restored.Select(r => r.Bid.Value));
        Assert.Equal(rows.Select(r => r.AskSize), restored.Select(r => r.AskSize.Value));
        Assert.Equal(rows.Select(r => r.TsEvent), restored.Select(r => r.EventTime.Value));
        Assert.Equal(rows.Select(r => r.TsInit), restored.Select(r => r.CreatedTime.Value));
        Assert.Single(archive.Segments("quotes", Sample.Btc.Value));
        Assert.Equal(before, await File.ReadAllBytesAsync(Path.Combine(_source.Root, file)));
        Assert.Empty(archive.Check());
    }

    [Fact]
    public async Task A_changed_source_is_refused_on_resume()
    {
        LocalObjectStore source = new(_source.Root);
        const string file = "quotes/BTCUSDT.BINANCE/1-2.parquet";
        await source.WriteAsync(file, stream => ParquetSerializer.SerializeAsync(new[] { new LegacyQuote() }, stream));
        LocalObjectStore target = new(_target.Root);
        await LegacyArchiveMigration.ConvertAsync(source, target);
        await source.WriteTextAsync(file, "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
    }

    [Fact]
    public async Task Nested_or_same_destinations_are_refused_before_writing()
    {
        LocalObjectStore source = new(_source.Root);
        await Assert.ThrowsAsync<ArgumentException>(() => LegacyArchiveMigration.ConvertAsync(source, source));
        await Assert.ThrowsAsync<ArgumentException>(() => LegacyArchiveMigration.ConvertAsync(source, new LocalObjectStore(Path.Combine(_source.Root, "nested"))));
        Assert.Empty(source.List(string.Empty));
    }

    [Fact]
    public async Task Unknown_source_objects_are_refused_not_dropped()
    {
        LocalObjectStore source = new(_source.Root);
        await source.WriteTextAsync("custom.json", "{}");
        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, new LocalObjectStore(_target.Root)));
    }

    [Fact]
    public async Task Fixed_scale_prices_survive_legacy_quote_conversion()
    {
        MemoryObjectStore source = new();
        MemoryObjectStore target = new();
        ScaledQuote row = new();
        await source.WriteAsync("quotes/BTCUSDT.BINANCE/2-2.parquet",
            stream => ParquetSerializer.SerializeAsync(new[] { row }, stream));

        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(source, target));

        QuoteTick expected = new(Sample.Btc, new Price(100.50m, 2), new Price(101.00m, 2),
            new Quantity(3m, 0), new Quantity(4m, 0), new UnixNanos(1), new UnixNanos(2));
        Assert.Equal(expected, Assert.Single(await new MarketArchive(target).QuoteTicksAsync(Sample.Btc)));
    }

    public sealed class ScaledQuote
    {
        public long TsEvent { get; set; } = 1;
        public long TsInit { get; set; } = 2;
        [ParquetDecimal(18, 2)] public decimal Bid { get; set; } = 100.50m;
        [ParquetDecimal(18, 2)] public decimal Ask { get; set; } = 101.00m;
        public decimal BidSize { get; set; } = 3m;
        public decimal AskSize { get; set; } = 4m;
        public byte PricePrecision { get; set; } = 2;
        public byte SizePrecision { get; set; }
    }

    public sealed class LegacyQuote
    {
        public long TsEvent { get; set; }
        public long TsInit { get; set; }
        public decimal Bid { get; set; }
        public decimal Ask { get; set; }
        public decimal BidSize { get; set; }
        public decimal AskSize { get; set; }
        public byte PricePrecision { get; set; }
        public byte SizePrecision { get; set; }
    }
}
