using System.Text.Json.Nodes;
using Bytex.Data.Tests.Support;
using Parquet.Serialization;

namespace Bytex.Data.Tests;

public sealed class LegacyArchiveMigrationTests : IDisposable
{
    private readonly TempDirectory _source = new();
    private readonly TempDirectory _target = new();
    public void Dispose() { _source.Dispose(); _target.Dispose(); }

    [Fact]
    public async Task Competing_definitions_cannot_overwrite_a_market_or_complete_on_resume()
    {
        LocalObjectStore source = new(_source.Root);
        LocalObjectStore target = new(_target.Root);
        JsonObject definition = JsonNode.Parse(InstrumentJson.Serialize(TestInstruments.BtcUsdt()))!.AsObject();
        definition["id"] = "BTCUSDT.BINANCE";
        definition["makerFee"] = 0.001m;
        await source.WriteTextAsync("instruments/a.json", definition.ToJsonString());
        definition["makerFee"] = 0.002m;
        await source.WriteTextAsync("instruments/b.json", definition.ToJsonString());
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
            Assert.False(target.Exists("migration/completed.json"));
            string key = Assert.Single(target.List("instruments")).Key;
            Assert.Equal(0.001m, InstrumentJson.Deserialize(target.ReadText(key)).MakerFee);
        }
    }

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
    public async Task Internal_catalog_lock_is_preserved_in_inventory_and_never_copied_as_data()
    {
        LocalObjectStore source = new(_source.Root);
        LocalObjectStore target = new(_target.Root);
        const string key = ".native-archives/.archive-owner.lock";
        await source.WriteTextAsync(key, "");
        await source.WriteTextAsync("bars/BTCUSDT.BINANCE-1-MINUTE-LAST-EXTERNAL/empty-spans.json", "[]");
        using (FileStream held = new(Path.Combine(_source.Root, key), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
        }
        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.Contains(key, target.ReadText("migration/completed.json"), StringComparison.Ordinal);
        Assert.True(source.Exists(key));
        Assert.False(target.Exists(key));
    }

    [Theory]
    [InlineData(".native-archives/.archive-owner.lock")]
    [InlineData(".native-archives/bundles/example/manifest.json")]
    public async Task Native_evidence_requires_review_before_migration(string key)
    {
        LocalObjectStore source = new(_source.Root);
        LocalObjectStore target = new(_target.Root);
        await source.WriteTextAsync(key, "private evidence");
        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.False(target.Exists("migration/completed.json"));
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

    [Theory]
    [InlineData("CORRUPTED")]
    [InlineData("[]")]
    public async Task Corrupt_completion_is_never_replaced_on_resume(string damage)
    {
        IObjectStore source = new MemoryObjectStore();
        IObjectStore target = new MemoryObjectStore();
        for (int i = 0; i < 2; i++)
        {
            await source.WriteAsync($"quotes/BTCUSDT.BINANCE/{i}.parquet",
                stream => ParquetSerializer.SerializeAsync(new[] { new LegacyQuote { Bid = i + 1 } }, stream));
        }

        Assert.Equal(2, await LegacyArchiveMigration.ConvertAsync(source, target));
        const string key = "migration/completed.json";
        await target.WriteTextAsync(key, damage);
        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.Equal(damage, target.ReadText(key));
    }

    [Fact]
    public async Task A_replaced_source_never_publishes_under_the_inventoried_hash()
    {
        LocalObjectStore source = new(_source.Root);
        const string key = "quotes/BTCUSDT.BINANCE/one.parquet";
        await source.WriteAsync(key, stream => ParquetSerializer.SerializeAsync(new[] { new LegacyQuote { Bid = 100m } }, stream));
        string path = Path.Combine(_source.Root, key);
        byte[] original = await File.ReadAllBytesAsync(path);
        using MemoryStream replacement = new();
        await ParquetSerializer.SerializeAsync(new[] { new LegacyQuote { Bid = 105m } }, replacement);

        IObjectStore target = new MemoryObjectStore();
        BoundaryFaultStore interrupted = new(target, name =>
        {
            if (name == "migration/source-inventory.json")
            {
                File.WriteAllBytes(path, replacement.ToArray());
            }
            return false;
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, interrupted));
        Assert.False(target.Exists("migration/completed.json"));
        Assert.Empty(new MarketArchive(target).Segments("quotes", Sample.Btc.Value));

        await File.WriteAllBytesAsync(path, original);
        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.Equal(100m, Assert.Single(await new MarketArchive(target).QuoteTicksAsync(Sample.Btc)).Bid.Value);
    }

    [Theory]
    [InlineData("id", false)]
    [InlineData("Id", false)]
    [InlineData("id", true)]
    public async Task Instrument_aliases_preserve_both_clocks_and_refuse_conflicts(string id, bool conflict)
    {
        IObjectStore source = new MemoryObjectStore();
        IObjectStore target = new MemoryObjectStore();
        JsonObject obj = JsonNode.Parse(InstrumentJson.Serialize(TestInstruments.BtcUsdt()))!.AsObject();
        obj.Remove("id");
        obj.Remove("eventTime");
        obj.Remove("createdTime");
        obj[id] = "BTCUSDT.BINANCE";
        obj[conflict ? "tsEvent" : "TsEvent"] = 1704067200000000001L;
        obj["TsInit"] = 1704067200000000002L;
        if (conflict)
        {
            obj["EventTime"] = 123L;
        }
        await source.WriteTextAsync("instruments/spot.json", obj.ToJsonString());
        if (conflict)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
            Assert.Empty(target.List("instruments"));
            return;
        }

        Assert.Equal(1, await LegacyArchiveMigration.ConvertAsync(source, target));
        var restored = new MarketArchive(target).Instrument(Sample.Btc)!;
        Assert.Equal(1704067200000000001L, restored.EventTime.Value);
        Assert.Equal(1704067200000000002L, restored.CreatedTime.Value);
    }

    [Fact]
    public async Task Missing_precision_cannot_turn_fractional_liquidity_into_whole_units()
    {
        IObjectStore target = await RefuseRowAsync("quotes", new MissingPrecision
        {
            Bid = 1.2345m, Ask = 1.2346m, BidSize = .1m, AskSize = .2m,
        });
        Assert.False(target.Exists("migration/completed.json"));
    }

    [Theory]
    [InlineData("precision")]
    [InlineData("quantity")]
    [InlineData("rounding")]
    [InlineData("trade")]
    [InlineData("bar")]
    [InlineData("action")]
    [InlineData("aggressor")]
    public async Task Unreadable_or_lossy_rows_are_rejected_before_publication(string damage)
    {
        IObjectStore target = damage switch
        {
            "precision" => await RefuseRowAsync("quotes", new LegacyQuote { PricePrecision = 25 }),
            "quantity" => await RefuseRowAsync("quotes", new LegacyQuote { BidSize = -5 }),
            "rounding" => await RefuseRowAsync("quotes", new LegacyQuote { Bid = 100.05m, PricePrecision = 1 }),
            "trade" => await RefuseRowAsync("trades", new MarketArchive.TradeRow { TradeId = " " }),
            "bar" => await RefuseRowAsync("bars", new MarketArchive.BarRow { Volume = -1 }),
            "action" => await RefuseRowAsync("book_deltas", new MarketArchive.DeltaRow { Action = 999 }),
            "aggressor" => await RefuseRowAsync("trades", new MarketArchive.TradeRow { TradeId = "one", Aggressor = 999 }),
            _ => throw new ArgumentOutOfRangeException(nameof(damage)),
        };
        Assert.False(target.Exists("migration/completed.json"));
    }

    private static async Task<IObjectStore> RefuseRowAsync<T>(string kind, T row) where T : class, new()
    {
        IObjectStore source = new MemoryObjectStore();
        IObjectStore target = new MemoryObjectStore();
        string key = kind == "bars" ? "BTCUSDT.BINANCE-1-MINUTE-LAST-EXTERNAL" : "BTCUSDT.BINANCE";
        await source.WriteAsync($"{kind}/{key}/1.parquet", stream => ParquetSerializer.SerializeAsync(new[] { row }, stream));
        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.Empty(target.List(kind));
        return target;
    }

    public sealed class MissingPrecision
    {
        public long TsEvent { get; set; }
        public long TsInit { get; set; }
        public decimal Bid { get; set; }
        public decimal Ask { get; set; }
        public decimal BidSize { get; set; }
        public decimal AskSize { get; set; }
    }

    [Fact]
    public async Task Every_supported_row_kind_survives_conversion_and_verified_resume()
    {
        IObjectStore source = new MemoryObjectStore();
        IObjectStore target = new MemoryObjectStore();
        Task Add<T>(string kind, T row) where T : class, new()
        {
            string key = kind == "bars" ? "BTCUSDT.BINANCE-1-MINUTE-LAST-EXTERNAL" : "BTCUSDT.BINANCE";
            return source.WriteAsync($"{kind}/{key}/1.parquet", stream => ParquetSerializer.SerializeAsync(new[] { row }, stream));
        }

        await Add("quotes", MarketArchive.QuoteRow.From(Sample.Quote(1)));
        await Add("trades", MarketArchive.TradeRow.From(Sample.Trade(2)));
        await Add("book_deltas", MarketArchive.DeltaRow.From(Sample.Delta(3, 1)));
        await Add("book_depth", MarketArchive.DepthRow.From(Sample.Depth(4, 2, 1)));
        await Add("bars", MarketArchive.BarRow.From(Sample.Bar(5)));
        await Add("funding", new MarketArchive.FundingRow { Rate = 1.2e-20m, EventTime = 5, CreatedTime = 6 });

        Assert.Equal(6, await LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.Equal(6, await LegacyArchiveMigration.ConvertAsync(source, target));
        MarketArchive archive = new(target);
        Assert.Equal(Sample.Quote(1), Assert.Single(await archive.QuoteTicksAsync(Sample.Btc)));
        Assert.Equal(Sample.Trade(2), Assert.Single(await archive.TradeTicksAsync(Sample.Btc)));
        Assert.Equal(Sample.Delta(3, 1), Assert.Single(await archive.OrderBookDeltasAsync(Sample.Btc)));
        Assert.Equal(Sample.Depth(4, 2, 1).Bids, Assert.Single(await archive.OrderBookDepthAsync(Sample.Btc)).Bids);
        Assert.Equal(Sample.Bar(5), Assert.Single(await archive.BarsAsync(Sample.BtcMinute)));
        Assert.Equal(1.2e-20m, Assert.Single(await archive.FundingRatesAsync(Sample.Btc)).Rate);
    }

    [Fact]
    public async Task Prior_commits_are_checked_against_source_rows_even_with_a_matching_source_hash()
    {
        const string key = "quotes/BTCUSDT.BINANCE/one.parquet";
        IObjectStore source = new MemoryObjectStore();
        IObjectStore target = new MemoryObjectStore();
        await source.WriteAsync(key, stream => ParquetSerializer.SerializeAsync(new[] { new LegacyQuote { Bid = 100m } }, stream));
        await LegacyArchiveMigration.ConvertAsync(source, target);
        target.Delete("migration/completed.json");
        string path = Assert.Single(target.List("quotes"), o => o.Key.Contains("/commits/", StringComparison.Ordinal)).Key;
        JsonNode manifest = JsonNode.Parse(target.ReadText(path))!;
        var segment = manifest["Segments"]![0]!;
        using MemoryStream data = new();
        await ParquetSerializer.SerializeAsync(new[] { new MarketArchive.QuoteRow { Bid = 105m } }, data);
        byte[] bytes = data.ToArray();
        await target.WriteAsync(segment["ObjectKey"]!.GetValue<string>(), stream => stream.WriteAsync(bytes).AsTask());
        segment["Bytes"] = bytes.Length;
        segment["Sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        await target.WriteTextAsync(path, manifest.ToJsonString());

        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyArchiveMigration.ConvertAsync(source, target));
        Assert.False(target.Exists("migration/completed.json"));
    }

    private sealed class NamedStore(string loc, IObjectStore inner) : IObjectStore
    {
        public string Location => loc;
        public IReadOnlyList<StoredObject> List(string p) => inner.List(p);
        public bool Exists(string k) => inner.Exists(k);
        public void Delete(string k) => inner.Delete(k);
        public void Move(string a, string b) => inner.Move(a, b);
        public string ReadText(string k) => inner.ReadText(k);
        public Task WriteTextAsync(string k, string t, CancellationToken ct = default) => inner.WriteTextAsync(k, t, ct);
        public Task<Stream> OpenReadAsync(string k, CancellationToken ct = default) => inner.OpenReadAsync(k, ct);
        public Task WriteAsync(string k, Func<Stream, Task> w, CancellationToken ct = default) => inner.WriteAsync(k, w, ct);
    }

    [Fact]
    public async Task Scheme_case_identical_or_nested_uri_stores_are_rejected_before_writing()
    {
        IObjectStore m = new MemoryObjectStore();
        await Assert.ThrowsAsync<ArgumentException>(() => LegacyArchiveMigration.ConvertAsync(new NamedStore("S3://b/a", m), new NamedStore("s3://b/a", new MemoryObjectStore())));
        await Assert.ThrowsAsync<ArgumentException>(() => LegacyArchiveMigration.ConvertAsync(new NamedStore("S3://b/a", m), new NamedStore("s3://b/a/sub", new MemoryObjectStore())));
        await Assert.ThrowsAsync<ArgumentException>(() => LegacyArchiveMigration.ConvertAsync(new NamedStore("s3://b/a/sub", m), new NamedStore("S3://b/a", new MemoryObjectStore())));
        Assert.Empty(m.List(string.Empty));
    }
}
