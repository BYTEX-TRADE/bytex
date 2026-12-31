using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Timing;
using Bytex.Data.Tests.Support;
using Parquet.Serialization;

namespace Bytex.Data.Tests;

public sealed class ArchiveIntegrityTests
{
    [Theory]
    [InlineData("nested")]
    [InlineData("Start")]
    [InlineData("End")]
    [InlineData("duplicate")]
    public async Task Invalid_commit_metadata_cannot_hide_or_reactivate_a_segment(string damage)
    {
        IObjectStore store = new MemoryObjectStore();
        MarketArchive archive = new(store);
        await archive.WriteQuoteTicksAsync([Sample.Quote(1)]);
        string key = Assert.Single(store.List("quotes"), o => o.Key.Contains("/commits/", StringComparison.Ordinal)).Key;
        if (damage == "nested")
        {
            store.Move(key, key.Replace("/commits/", "/commits/nested/", StringComparison.Ordinal));
        }
        else if (damage == "duplicate")
        {
            await archive.WriteQuoteTicksAsync([Sample.Quote(2)]);
            await archive.ConsolidateAsync("quotes", Sample.Btc.Value);
            key = Assert.Single(store.List("quotes"), o => o.Key.Contains("/commits/", StringComparison.Ordinal)
                && JsonNode.Parse(store.ReadText(o.Key))!["Replaces"]!.AsArray().Count > 0).Key;
            await store.WriteTextAsync(key, store.ReadText(key)[..^1] + ",\"Replaces\":[]}");
        }
        else
        {
            JsonNode manifest = JsonNode.Parse(store.ReadText(key))!;
            manifest["Segments"]![0]!.AsObject().Remove(damage);
            await store.WriteTextAsync(key, manifest.ToJsonString());
        }

        Exception? error = await Record.ExceptionAsync(() => archive.QuoteTicksAsync(Sample.Btc, Sample.At(1)));
        Assert.True(error is JsonException or InvalidDataException, $"Unsafe {damage} manifest accepted");
    }

    [Fact]
    public async Task An_instrument_must_match_its_storage_key_on_both_read_paths()
    {
        IObjectStore store = new MemoryObjectStore();
        MarketArchive archive = new(store);
        await archive.WriteInstrumentsAsync([TestInstruments.BtcUsdt()]);
        var key = Assert.Single(store.List("instruments")).Key;
        string original = store.ReadText(key);
        string other = original.Replace("BTCUSDT", "ETHUSDT", StringComparison.Ordinal);
        Assert.NotEqual(original, other);
        await store.WriteTextAsync(key, other);

        Assert.Throws<InvalidDataException>(() => archive.Instrument(Sample.Btc));
        Assert.Throws<InvalidDataException>(() => archive.Instruments());
    }

    [Fact]
    public async Task A_batch_and_a_standalone_delta_retain_input_order_on_a_tie()
    {
        IObjectStore store = new MemoryObjectStore();
        var add = Sample.Delta(7, 1);
        var update = Sample.Delta(7, 2, BookAction.Update);
        var remove = Sample.Delta(7, 3, BookAction.Delete);
        var batch = new OrderBookDeltas(Sample.Btc, [add, update], RecordFlags.Last, 2, update.EventTime, update.CreatedTime);
        await new MarketArchive(store).WriteAsync([batch, remove]);
        Assert.Equal(new[] { add, update, remove }, await new MarketArchive(store).OrderBookDeltasAsync(Sample.Btc));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_revision_follows_its_original_across_a_backfill(bool consolidate)
    {
        MarketArchive archive = new(new MemoryObjectStore());
        var first = Sample.Bar(10);
        var revision = Sample.Bar(10, 42011m) with { IsRevision = true };
        await archive.WriteBarsAsync([first]);
        await archive.WriteBarsAsync([Sample.Bar(5), revision]);
        if (consolidate)
        {
            await archive.ConsolidateAsync("bars", Sample.BtcMinute.ToString());
        }

        Assert.Equal(new[] { Sample.Bar(5), first, revision }, await archive.BarsAsync(Sample.BtcMinute));
    }

    [Fact]
    public async Task MidnightOpenStampSurvivesAlongsideLegacyBarsAndConsolidation()
    {
        var midnight = UnixNanos.FromSeconds(1_704_067_200);
        var clock = new TestClock(midnight);
        List<Bar> bars = [];
        var aggregator = new TimeBarAggregator(TestInstruments.BtcUsdt(), Sample.BtcMinute, bars.Add, clock,
            timestampOnClose: false);
        aggregator.Start();
        aggregator.HandleTradeTick(Sample.Trade(0));
        foreach (var timer in clock.AdvanceTime(midnight.AddNanos(UnixNanos.NanosPerMinute))) { timer.Handle(); }
        var opening = Assert.Single(bars);
        Assert.Equal(midnight, opening.EventTime);

        var store = new MemoryObjectStore();
        var legacy = Sample.Bar(2 * UnixNanos.NanosPerMinute);
        var row = MarketArchive.BarRow.From(legacy);
        // The earlier Parquet schema had no column for the timestamp convention.
        var old = new
        {
            row.EventTime, row.CreatedTime, row.Open, row.High, row.Low, row.Close, row.Volume,
            row.PricePrecision, row.SizePrecision, row.IsRevision,
        };
        string prefix = "bars/" + ObjectKeyCodec.Encode(Sample.BtcMinute.ToString());
        ArchiveJournal journal = new(store);
        var segment = await journal.StageAsync(prefix, row.CreatedTime, row.CreatedTime, 1, 0,
            stream => ParquetSerializer.SerializeAsync(new[] { old }, stream), default);
        await journal.PublishAsync(prefix, [segment], [], default);

        var archive = new MarketArchive(store);
        await archive.WriteBarsAsync([opening]);
        async Task CheckBars()
        {
            var restored = await archive.BarsAsync(Sample.BtcMinute);
            Assert.Equal(new[] { opening, legacy }, restored);
            Assert.Equal(JsonSerializer.Serialize(opening), JsonSerializer.Serialize(restored[0]));
            Assert.True(MarketArchive.StoredBarRow.From(restored[0]).TimestampOnOpen);
            Assert.False(MarketArchive.StoredBarRow.From(restored[1]).TimestampOnOpen);
            List<Bar> replay = [];
            await foreach (var bar in archive.StreamBarsAsync(Sample.BtcMinute)) { replay.Add(bar); }
            Assert.Equal(new[] { opening, legacy }, replay);
        }

        await CheckBars();
        Assert.Equal(2, await archive.ConsolidateAsync("bars", Sample.BtcMinute.ToString()));
        await CheckBars();
    }

    [Fact]
    public async Task Bounded_stream_ties_respect_publication_order()
    {
        MarketArchive archive = new(new MemoryObjectStore());
        await archive.WriteTradeTicksAsync([Sample.Trade(10, "first")]);
        await archive.WriteTradeTicksAsync([Sample.Trade(5), Sample.Trade(10, "second")]);
        List<string> ids = [];
        await foreach (var trade in archive.StreamTradeTicksAsync(Sample.Btc, Sample.At(10), Sample.At(10)))
        {
            ids.Add(trade.TradeId.Value);
        }

        Assert.Equal(new[] { "first", "second" }, ids);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Consolidation_keeps_multiplicity_inside_each_write_but_collapses_a_redownload(bool redownload)
    {
        MarketArchive archive = new(new MemoryObjectStore());
        QuoteTick[] quotes = [Sample.Quote(1, 100m), Sample.Quote(1, 101m), Sample.Quote(1, 100m)];
        await archive.WriteQuoteTicksAsync(quotes);
        if (redownload)
        {
            await archive.WriteQuoteTicksAsync(quotes);
        }

        await archive.WriteQuoteTicksAsync([Sample.Quote(2, 100m)]);
        Assert.Equal(4, await archive.ConsolidateAsync("quotes", Sample.Btc.Value));
        Assert.Equal(new[] { 100m, 101m, 100m, 100m }, (await archive.QuoteTicksAsync(Sample.Btc)).Select(t => t.Bid.Value));
    }

    [Theory]
    [InlineData("bx-candle:v2/BINANCE/BTCUSDT/tick_imbalance/10/last/computed")]
    [InlineData("bx-candle:v2/BINANCE/BTCUSDT/MINUTE/1/last/provider")]
    public async Task Equivalent_series_keys_identify_the_same_maintenance_target(string key)
    {
        MarketArchive archive = new(new MemoryObjectStore());
        CandleSeries series = CandleSeries.Parse(key);
        await archive.WriteBarsAsync([Sample.Bar(1, candleSeries: series), Sample.Bar(2, candleSeries: series)]);
        await archive.WriteBarsAsync([Sample.Bar(2, candleSeries: series), Sample.Bar(3, candleSeries: series)]);
        Assert.Equal(2, archive.Segments("bars", key).Count);
        Assert.Equal(3, await archive.ConsolidateAsync("bars", key));
        Assert.Single(archive.Segments("bars", series.ToString()));
        Assert.Equal(3, (await archive.BarsAsync(series)).Count);
    }

    [Fact]
    public async Task Mixed_precision_quote_and_bar_keep_the_finer_values()
    {
        IObjectStore store = new MemoryObjectStore();
        MarketArchive archive = new(store);
        var quote = Sample.Quote(1) with
        {
            Bid = Price.Parse("42000"), Ask = Price.Parse("42000.01"),
            BidSize = Quantity.Parse("1"), AskSize = Quantity.Parse("0.001"),
        };
        var bar = Sample.Bar(1) with
        {
            Open = Price.Parse("42000.01"), High = Price.Parse("42000.20"),
            Low = Price.Parse("41999.80"), Close = Price.Parse("42000"),
        };
        await archive.WriteAsync([quote, bar]);
        MarketArchive reopened = new(store);
        var restored = Assert.Single(await reopened.QuoteTicksAsync(Sample.Btc));
        Assert.Equal(quote.Ask.Value, restored.Ask.Value);
        Assert.Equal(quote.AskSize.Value, restored.AskSize.Value);
        var candle = Assert.Single(await reopened.BarsAsync(Sample.BtcMinute));
        Assert.Equal(.40m, candle.High.Value - candle.Low.Value);
        Assert.Equal(bar.Open.Value, candle.Open.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Precision_must_cover_both_sides_and_every_depth_level(bool bids)
    {
        IObjectStore store = new MemoryObjectStore();
        var rows = new OrderBookDepth(Sample.Btc,
            bids ? [new BookLevel(Price.Parse("100.00"), Quantity.Parse("1"), 1),
                new BookLevel(Price.Parse("99.995"), Quantity.Parse("0.4"), 2)] : [],
            [new BookLevel(Price.Parse("100.1"), Quantity.Parse("1"), 1),
                new BookLevel(Price.Parse("100.125"), Quantity.Parse("0.25"), 1)],
            RecordFlags.Snapshot, 1, Sample.At(0), Sample.At(0));
        await new MarketArchive(store).WriteOrderBookDepthAsync([rows]);
        var restored = Assert.Single(await new MarketArchive(store).OrderBookDepthAsync(Sample.Btc));
        Assert.Equal(100.125m, restored.Asks[1].Price.Value);
        Assert.Equal(.25m, restored.Asks[1].Size.Value);
        if (bids)
        {
            Assert.Equal(99.995m, restored.Bids[1].Price.Value);
            Assert.Equal(.4m, restored.Bids[1].Size.Value);
        }
    }

    [Fact]
    public async Task Sub_atto_funding_rates_round_trip_including_sign_after_consolidation()
    {
        IObjectStore store = new MemoryObjectStore();
        MarketArchive archive = new(store);
        decimal[] rates = [1e-28m, -1.2345678901234567890123456789m, 1.23e-20m, .0001m];
        for (int i = 0; i < rates.Length; i++)
        {
            await archive.WriteFundingRatesAsync([new FundingRateUpdate(Sample.Btc, rates[i], null, Sample.At(i), Sample.At(i))]);
        }

        Assert.Equal(rates.Length, await archive.ConsolidateAsync("funding", Sample.Btc.Value));
        Assert.Equal(rates, (await new MarketArchive(store).FundingRatesAsync(Sample.Btc)).Select(r => r.Rate));
    }

    [Fact]
    public async Task Earlier_funding_segments_survive_a_mixed_scale_consolidation()
    {
        IObjectStore store = new MemoryObjectStore();
        MarketArchive archive = new(store);
        await archive.WriteFundingRatesAsync([new FundingRateUpdate(Sample.Btc, .01m, null, Sample.At(0), Sample.At(0))]);
        string key = Assert.Single(store.List("funding"), o => o.Key.Contains("/commits/", StringComparison.Ordinal)).Key;
        JsonNode manifest = JsonNode.Parse(store.ReadText(key))!;
        var segment = manifest["Segments"]![0]!;
        using MemoryStream data = new();
        const decimal oldRate = -0.000123456789012345m;
        await Parquet.Serialization.ParquetSerializer.SerializeAsync(
            new[] { new EarlierFunding { Rate = oldRate, EventTime = Sample.At(0).Value, CreatedTime = Sample.At(0).Value } }, data);
        byte[] bytes = data.ToArray();
        await store.WriteAsync(segment["ObjectKey"]!.GetValue<string>(), stream => stream.WriteAsync(bytes).AsTask());
        segment["Bytes"] = bytes.Length;
        segment["Sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        await store.WriteTextAsync(key, manifest.ToJsonString());

        Assert.Equal(oldRate, Assert.Single(await archive.FundingRatesAsync(Sample.Btc)).Rate);
        await archive.WriteFundingRatesAsync([new FundingRateUpdate(Sample.Btc, 1e-24m, null, Sample.At(1), Sample.At(1))]);
        await archive.ConsolidateAsync("funding", Sample.Btc.Value);
        Assert.Equal(new[] { oldRate, 1e-24m }, (await archive.FundingRatesAsync(Sample.Btc)).Select(t => t.Rate));
    }

    public sealed class EarlierFunding
    {
        public long EventTime { get; set; }
        public long CreatedTime { get; set; }
        public decimal Rate { get; set; }
        public long NextFundingTime { get; set; }
    }
}
